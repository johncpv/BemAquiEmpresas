import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import {
  correctProjectTime, deleteProjectTime, getExportProjectTimeEntriesUrl, getGetMyTimerQueryKey, getGetProjectCostsQueryKey, getGetProjectTimeEntriesQueryKey,
  logProjectTime, startMyTimer, stopProjectTimer, useGetMyTimer, useGetProjectStages, useGetProjectTimeEntries,
} from '@/api/generated/bemaqui'
import type { ProjectTimeEntryView, ProjectTimeView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { DateInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ExportMenu } from '@/components/ui/export-menu'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Tag } from '@/components/ui/tag'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { today as todayIso } from '../../finance/receivables/receivables'
import { clockText, MY_TIME_DICAS } from './my-time'
import {
  barText, barTone, barWidth, defaultStage, durationError, durationInput, durationText, loggableStages, minWorkDate, parseDuration, TIME_DESCRIPTION_MAX, TIME_DICAS,
  TIME_REASON_MAX,
} from './time'

const primaryClass = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const linkClass = 'text-sm font-semibold text-primary underline-offset-2 hover:underline'
const BAR = { ok: 'bg-ok', warn: 'bg-warn', crit: 'bg-crit', neutral: 'bg-muted-foreground' } as const

type Dialog = { kind: 'log' } | { kind: 'correct'; entry: ProjectTimeEntryView } | { kind: 'delete'; entry: ProjectTimeEntryView }

/**
 * Aba Horas do projeto de serviço (EXE-04a CA 9): previsto × lançado por etapa (barra âmbar acima de 90%, vermelha acima de 100%, sempre com o
 * número); por pessoa e todos os lançamentos só para quem edita o projeto ou vê custo; os próprios lançamentos sempre; valores em reais só com
 * "Ver custo e margem" (o servidor nem manda os campos). Diálogo "Lançar horas" com a etapa atual marcada e o próximo passo.
 */
export function ProjectTimeTab({ projectId }: { projectId: string }) {
  const query = useGetProjectTimeEntries(projectId)
  const [dialog, setDialog] = useState<Dialog | null>(null)
  const [lastStage, setLastStage] = useState<string | null>(null)
  if (query.isPending) return <Skeleton className="h-48" />
  if (query.isError) return <ErrorState title="Não foi possível carregar as horas." message="Verifique a conexão e tente de novo." onRetry={() => query.refetch()} />
  const view = query.data
  const entries = view.entries ?? []
  const logButton = view.canLog ? <button type="button" className={primaryClass} onClick={() => setDialog({ kind: 'log' })}>Lançar horas</button> : null

  return (
    <section aria-label="Horas do projeto" className="space-y-4">
      {view.frozen ? <p role="status" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Projeto encerrado: custos congelados.</p> : null}
      {view.linkWarning ? <p role="status" className="rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">{view.linkWarning}</p> : null}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-muted-foreground tabular-nums">
          {barText({ plannedHours: view.plannedHours, loggedHours: view.loggedHours, percent: view.plannedHours > 0 ? Math.round((view.loggedHours / view.plannedHours) * 1000) / 10 : null })}
          {view.amount !== undefined && view.amount !== null ? <> · <Money value={view.amount} /></> : null}
        </p>
        <span className="flex flex-wrap items-center gap-2">
          <ExportMenu formats={['xlsx']} fileBase="horas-do-projeto" empty={entries.length === 0} url={(format) => getExportProjectTimeEntriesUrl(projectId, { format })} />
          {logButton}
        </span>
      </div>
      {view.openTimers && view.openTimers.length > 0 ? <OpenTimers view={view} /> : null}
      {lastStage ? <AfterLog projectId={projectId} stageId={lastStage} onAgain={() => setDialog({ kind: 'log' })} onDismiss={() => setLastStage(null)} /> : null}
      <StageBars view={view} />
      {view.canLog && view.myEmployeeId ? <StartTimer view={view} /> : null}
      {view.people && view.people.length > 0 ? <People view={view} /> : null}
      {entries.length === 0
        ? <EmptyState title="Nenhuma hora lançada ainda." description={view.canLog ? 'Lance as horas trabalhadas em cada etapa para ver o custo contra o previsto.' : undefined} action={logButton ?? undefined} />
        : <Entries view={view} onCorrect={(entry) => setDialog({ kind: 'correct', entry })} onDelete={(entry) => setDialog({ kind: 'delete', entry })} />}
      {dialog?.kind === 'log' || dialog?.kind === 'correct'
        ? <TimeEntryDialog view={view} entry={dialog.kind === 'correct' ? dialog.entry : null} open onOpenChange={(o) => { if (!o) setDialog(null) }}
          onLogged={(stageId) => setLastStage(stageId)} />
        : null}
      {dialog?.kind === 'delete' ? <DeleteEntryDialog view={view} entry={dialog.entry} open onOpenChange={(o) => { if (!o) setDialog(null) }} /> : null}
    </section>
  )
}

/** "Iniciar cronômetro" na etapa atual (EXE-04b CA 1): o início é o relógio do servidor; com um aberto, mostra onde ele está. */
function StartTimer({ view }: { view: ProjectTimeView }) {
  const client = useQueryClient()
  const mine = useGetMyTimer()
  const idempotency = useIdempotencyKey()
  const [busy, setBusy] = useState(false)
  const stage = (view.stages ?? []).find((s) => s.current && (s.status === 'Ready' || s.status === 'InProgress' || s.status === 'AwaitingApproval'))
  if (!stage || mine.isPending) return null
  const running = mine.data?.timer
  if (running) {
    return <p className="text-sm text-muted-foreground">Seu cronômetro está aberto em {running.projectNumber}, etapa {running.stageCode}. Pare na barra do topo.</p>
  }

  const start = async () => {
    setBusy(true)
    try {
      await startMyTimer({ projectId: view.projectId, stageId: stage.id }, idempotency.options)
      idempotency.renew()
      notifySuccess('Cronômetro iniciado.')
      await client.invalidateQueries({ queryKey: getGetMyTimerQueryKey() })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível iniciar o cronômetro. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <p className="flex flex-wrap items-center gap-2 text-sm">
      <button type="button" disabled={busy} className="min-h-10 rounded-md border border-border px-3 py-2 font-semibold disabled:opacity-60" onClick={() => void start()}>
        Iniciar cronômetro na etapa {stage.code}
      </button>
      <Dica nome="Cronômetro" texto={MY_TIME_DICAS.cronometro} />
    </p>
  )
}

/** Cronômetros abertos no projeto (EXE-04b CA 5): quem edita o projeto vê e pode parar o de outra pessoa. */
function OpenTimers({ view }: { view: ProjectTimeView }) {
  const refresh = useRefresh(view.projectId)
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const stop = async (timerId: string, name: string) => {
    try {
      const result = await stopProjectTimer(view.projectId, timerId, idempotency.options)
      idempotency.renew()
      notifySuccess(result.outcome === 'Recorded' ? `Cronômetro de ${name} parado: ${durationText(result.minutes ?? 0)} lançadas.` : (result.message ?? 'Cronômetro parado.'))
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível parar o cronômetro. Tente de novo.')
    }
    await refresh()
    await client.invalidateQueries({ queryKey: getGetMyTimerQueryKey() })
  }

  return (
    <div className="rounded-md border border-border">
      <div className="border-b border-border bg-muted px-3 py-2 text-xs font-semibold text-muted-foreground">Cronômetros abertos</div>
      <ul className="divide-y divide-border">
        {(view.openTimers ?? []).map((t) => (
          <li key={t.id} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2 text-sm">
            <span>{t.employeeName} · Etapa {t.stageCode} · <span className="tabular-nums">{clockText(t.elapsedSeconds)}</span></span>
            <button type="button" className={linkClass} onClick={() => void stop(t.id, t.employeeName)}>Parar</button>
          </li>
        ))}
      </ul>
    </div>
  )
}

/** Próximo passo depois de lançar: "Lançar outra" e, com o checklist da etapa completo, "Concluir etapa" (na aba Etapas). */
function AfterLog({ projectId, stageId, onAgain, onDismiss }: { projectId: string; stageId: string; onAgain: () => void; onDismiss: () => void }) {
  const navigate = useNavigate()
  const stages = useGetProjectStages(projectId)
  const stage = (stages.data?.stages ?? []).find((s) => s.id === stageId)
  const ready = stage?.status === 'InProgress' && stage.checklistTotal > 0 && stage.checklistDone === stage.checklistTotal
  return (
    <NextSteps onDismiss={onDismiss} steps={[
      { label: 'Lançar outra', onSelect: onAgain },
      ...(ready ? [{ label: 'Concluir etapa', onSelect: () => void navigate({ to: '/app/projetos/$id', params: { id: projectId }, search: { aba: 'etapas' } } as never) }] : []),
    ]} />
  )
}

function StageBars({ view }: { view: ProjectTimeView }) {
  return (
    <div className="rounded-md border border-border">
      <div className="flex items-center gap-1 border-b border-border bg-muted px-3 py-2 text-xs font-semibold text-muted-foreground">
        Previsto × lançado por etapa<Dica nome="Previstas" texto={TIME_DICAS.previstas} />
      </div>
      <ul className="divide-y divide-border">
        {(view.stages ?? []).map((s) => {
          const tone = barTone(s.percent)
          return (
            <li key={s.id} className="px-3 py-2 text-sm">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="inline-flex items-center gap-2">
                  <span aria-hidden="true" className="inline-flex size-6 items-center justify-center rounded bg-rail font-display text-xs font-extrabold text-signal">{s.code}</span>
                  <b>{s.name}</b>{s.current ? <Tag>Etapa atual</Tag> : null}
                </span>
                <span className={cn('tabular-nums', tone === 'crit' && 'font-semibold text-crit-ink', tone === 'warn' && 'font-semibold text-warn-ink')}>
                  {barText(s)}{s.amount !== undefined && s.amount !== null ? <> · <Money value={s.amount} /></> : null}
                </span>
              </div>
              <div className="mt-1 h-2 overflow-hidden rounded-full bg-muted" role="presentation">
                <div className={cn('h-full rounded-full', BAR[tone])} style={{ width: `${barWidth(s.percent)}%` }} />
              </div>
            </li>
          )
        })}
      </ul>
    </div>
  )
}

function People({ view }: { view: ProjectTimeView }) {
  const withCost = (view.people ?? []).some((p) => p.amount !== undefined && p.amount !== null)
  return (
    <div className="overflow-x-auto rounded-md border border-border">
      <table className="w-full text-sm">
        <caption className="bg-muted px-3 py-2 text-left text-xs font-semibold text-muted-foreground">Por pessoa</caption>
        <thead className="text-left text-xs text-muted-foreground">
          <tr><th className="px-3 py-2 font-semibold">Funcionário</th><th className="px-3 py-2 text-right font-semibold">Horas</th>{withCost ? <th className="px-3 py-2 text-right font-semibold">Custo</th> : null}</tr>
        </thead>
        <tbody>
          {(view.people ?? []).map((p) => (
            <tr key={p.employeeId} className="border-t border-border">
              <td className="px-3 py-2">{p.name}</td>
              <td className="px-3 py-2 text-right tabular-nums">{p.hours.toLocaleString('pt-BR', { maximumFractionDigits: 2 })} h</td>
              {withCost ? <td className="px-3 py-2 text-right"><Money value={p.amount ?? 0} /></td> : null}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function Entries({ view, onCorrect, onDelete }: { view: ProjectTimeView; onCorrect: (e: ProjectTimeEntryView) => void; onDelete: (e: ProjectTimeEntryView) => void }) {
  return (
    <div className="space-y-2">
      <h3 className="text-sm font-semibold">{view.byPerson ? 'Lançamentos' : 'Meus lançamentos'}</h3>
      <ul className="space-y-2" aria-label="Lançamentos de horas">
        {(view.entries ?? []).map((e) => (
          <li key={e.id} className="rounded-md border border-border bg-card p-3 text-sm">
            <div className="flex flex-wrap items-start justify-between gap-2">
              <span>
                <b className="tabular-nums">{formatDate(e.workDate)}</b> · {e.stageCode} · <span className="tabular-nums">{durationText(e.minutes)}</span>{e.origin === 'Timer' ? ' · Cronômetro' : null}
                {view.byPerson ? <> · {e.employeeName}</> : null}
              </span>
              <span className="inline-flex flex-wrap items-center gap-2">
                {e.amount !== undefined && e.amount !== null ? <Money value={e.amount} /> : null}
                {e.costMissing ? <span className="inline-flex items-center"><StatusChip tone="warn">Sem custo-hora</StatusChip><Dica nome="Sem custo-hora" texto={TIME_DICAS.semCusto} /></span> : null}
              </span>
            </div>
            {e.description ? <p className="mt-1 whitespace-pre-line text-muted-foreground">{e.description}</p> : null}
            <p className="mt-1 text-xs text-muted-foreground">
              {e.recordedByOther && e.recordedByName ? `Lançado por ${e.recordedByName}` : null}
              {e.correctedAt ? `${e.recordedByOther && e.recordedByName ? ' · ' : ''}Corrigido em ${formatDate(e.correctedAt.slice(0, 10))}${e.correctionReason ? `: ${e.correctionReason}` : ''}` : null}
            </p>
            {e.canChange ? (
              <div className="mt-2 flex gap-3">
                <button type="button" className={linkClass} onClick={() => onCorrect(e)}>Corrigir</button>
                <button type="button" className={linkClass} onClick={() => onDelete(e)}>Excluir</button>
              </div>
            ) : null}
          </li>
        ))}
      </ul>
    </div>
  )
}

/** Precisa de motivo: quem corrige não é o autor no prazo (o servidor decide; aqui só pede o campo quando dá para saber). */
function needsReason(view: ProjectTimeView, entry: ProjectTimeEntryView | null, today: string): boolean {
  if (!entry) return false
  const own = entry.mine && !entry.recordedByOther
  return !own || entry.workDate < minWorkDate(today, view.retroactiveDays)
}

function useRefresh(projectId: string) {
  const client = useQueryClient()
  return async () => {
    await client.invalidateQueries({ queryKey: getGetProjectTimeEntriesQueryKey(projectId) })
    await client.invalidateQueries({ queryKey: getGetProjectCostsQueryKey(projectId) })
  }
}

function fieldErrors(e: ApiError, set: (errors: Record<string, string>) => void) {
  const next: Record<string, string> = {}
  for (const [key, messages] of Object.entries(e.fields)) next[key] = messages[0] ?? e.message
  set(next)
  return true
}

/** "Lançar horas" e "Corrigir" (CA 1, 3 e 5): etapa (a atual marcada), dia, duração, descrição; quem edita escolhe o funcionário. */
function TimeEntryDialog({ view, entry, open, onOpenChange, onLogged }: {
  view: ProjectTimeView
  entry: ProjectTimeEntryView | null
  open: boolean
  onOpenChange: (open: boolean) => void
  onLogged: (stageId: string) => void
}) {
  const today = todayIso()
  const canEdit = view.canLogForOthers
  const stages = loggableStages(view.stages ?? [], canEdit)
  const [stageId, setStageId] = useState('')
  const [employeeId, setEmployeeId] = useState('')
  const [date, setDate] = useState(today)
  const [duration, setDuration] = useState('')
  const [description, setDescription] = useState('')
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [tried, setTried] = useState(false)
  const idempotency = useIdempotencyKey()
  const refresh = useRefresh(view.projectId)
  const stage = (view.stages ?? []).find((s) => s.id === stageId)
  const askReason = entry ? needsReason(view, entry, today) : stage?.status === 'Done'
  const minDate = entry && askReason ? undefined : minWorkDate(today, view.retroactiveDays)

  const reset = () => {
    setStageId(entry?.stageId ?? defaultStage(view.stages ?? [], canEdit))
    setEmployeeId(entry?.employeeId ?? view.myEmployeeId ?? '')
    setDate(entry?.workDate ?? today)
    setDuration(entry ? durationInput(entry.minutes) : '')
    setDescription(entry?.description ?? '')
    setReason('')
    setErrors({})
    setTried(false)
  }

  const minutes = parseDuration(duration)
  const localErrors: Record<string, string> = {}
  if (!entry && !stageId) localErrors.stageId = 'Escolha a etapa.'
  if (!entry && !employeeId) localErrors.employeeId = 'Escolha o funcionário.'
  if (!date) localErrors.workDate = 'Informe o dia.'
  else if (date > today) localErrors.workDate = 'A data não pode ser depois de hoje.'
  else if (minDate && date < minDate) localErrors.workDate = `Lance horas de até ${view.retroactiveDays} dias atrás.`
  const durationProblem = durationError(minutes)
  if (durationProblem) localErrors.minutes = durationProblem
  if (askReason && !reason.trim()) localErrors.reason = 'Informe o motivo.'
  const shown = { ...(tried ? localErrors : {}), ...errors }

  const confirm = async () => {
    setTried(true)
    if (Object.keys(localErrors).length > 0) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: Object.fromEntries(Object.entries(localErrors).map(([k, v]) => [k, [v]])) })
    const text = description.trim() || null
    if (entry) {
      await correctProjectTime(view.projectId, entry.id, { workDate: date, minutes: minutes!, description: text, reason: reason.trim() || null, version: entry.version }, idempotency.options)
    } else {
      await logProjectTime(view.projectId, {
        stageId, workDate: date, minutes: minutes!, description: text, employeeId: employeeId && employeeId !== view.myEmployeeId ? employeeId : null, reason: reason.trim() || null,
      }, idempotency.options)
      onLogged(stageId)
    }
    idempotency.renew()
    await refresh()
  }

  const employees = view.employees ?? []
  return (
    <ConfirmDialog size="lg" open={open} onOpenChange={onOpenChange} onOpen={reset} verb={entry ? 'Corrigir' : 'Lançar horas'} done={entry ? 'Corrigido' : 'Horas lançadas'}
      title={entry ? 'Corrigir horas' : 'Lançar horas'} description={entry ? `${formatDate(entry.workDate)} · ${entry.stageCode} · ${durationText(entry.minutes)}` : undefined}
      onConfirm={confirm} onFieldErrors={(e) => fieldErrors(e, setErrors)} onReload={refresh}>
      {!entry ? (
        <Field label="Etapa" required error={shown.stageId}>
          {(f) => (
            <select {...f} value={stageId} onChange={(e) => { setStageId(e.target.value); setErrors({}) }} className={inputClass}>
              {stages.length === 0 ? <option value="">Nenhuma etapa aceita horas agora</option> : null}
              {stages.map((s) => <option key={s.id} value={s.id}>{s.code} {s.name}{s.current ? ' (atual)' : ''}{s.status === 'Done' ? ' (concluída)' : ''}</option>)}
            </select>
          )}
        </Field>
      ) : null}
      {!entry && canEdit && employees.length > 0 ? (
        <Field label="Funcionário" required error={shown.employeeId}>
          {(f) => (
            <select {...f} value={employeeId} onChange={(e) => { setEmployeeId(e.target.value); setErrors({}) }} className={inputClass}>
              <option value="">Escolha</option>
              {employees.map((o) => <option key={o.id} value={o.id}>{o.name}{o.id === view.myEmployeeId ? ' (eu)' : ''}</option>)}
            </select>
          )}
        </Field>
      ) : null}
      <Field label="Dia" dica={TIME_DICAS.retroativo} required error={shown.workDate}
        hint={minDate ? `De ${formatDate(minDate)} até hoje.` : undefined}>
        {(f) => <DateInput {...f} value={date} onChange={(v) => { setDate(v); setErrors({}) }} className={inputClass} />}
      </Field>
      <Field label="Duração" required error={shown.minutes} hint="Ex.: 1:30, 1,5 ou 45min.">
        {(f) => <input {...f} value={duration} inputMode="decimal" onChange={(e) => { setDuration(e.target.value); setErrors({}) }} className={cn(inputClass, 'tabular-nums')} autoComplete="off" />}
      </Field>
      <Field label="O que foi feito" error={shown.description}>
        {(f) => (
          <>
            <textarea {...f} value={description} maxLength={TIME_DESCRIPTION_MAX} onChange={(e) => setDescription(e.target.value)} rows={3} className={inputClass} />
            <span className="block text-right text-xs tabular-nums text-muted-foreground">{description.length}/{TIME_DESCRIPTION_MAX}</span>
          </>
        )}
      </Field>
      {askReason ? (
        <Field label="Motivo" required error={shown.reason}>
          {(f) => <input {...f} value={reason} maxLength={TIME_REASON_MAX} onChange={(e) => setReason(e.target.value)} className={inputClass} autoComplete="off" />}
        </Field>
      ) : null}
    </ConfirmDialog>
  )
}

/** "Excluir" (CA 5 e 6): a exclusão estorna o custo na razão; quem não é o autor no prazo informa o motivo. */
function DeleteEntryDialog({ view, entry, open, onOpenChange }: { view: ProjectTimeView; entry: ProjectTimeEntryView; open: boolean; onOpenChange: (open: boolean) => void }) {
  const today = todayIso()
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const idempotency = useIdempotencyKey()
  const refresh = useRefresh(view.projectId)
  const askReason = needsReason(view, entry, today)
  const confirm = async () => {
    if (askReason && !reason.trim()) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: { reason: ['Informe o motivo.'] } })
    await deleteProjectTime(view.projectId, entry.id, { version: entry.version, reason: reason.trim() || null }, idempotency.options)
    idempotency.renew()
    await refresh()
  }

  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} onOpen={() => { setReason(''); setErrors({}) }} verb="Excluir" done="Excluído" title="Excluir lançamento de horas"
      description={`${formatDate(entry.workDate)} · ${entry.stageCode} · ${durationText(entry.minutes)}. O custo dessas horas sai do projeto.`}
      onConfirm={confirm} onFieldErrors={(e) => fieldErrors(e, setErrors)} onReload={refresh}>
      {askReason ? (
        <Field label="Motivo" required error={errors.reason}>
          {(f) => <input {...f} value={reason} maxLength={TIME_REASON_MAX} onChange={(e) => setReason(e.target.value)} className={inputClass} autoComplete="off" />}
        </Field>
      ) : null}
    </ConfirmDialog>
  )
}
