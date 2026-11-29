import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getGetMyTimeEntriesQueryKey, getGetMyTimerQueryKey, logProjectTime, startMyTimer, useGetMyTimeEntries, useGetMyTimer,
} from '@/api/generated/bemaqui'
import type { MyWeekView, TimeTarget } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { DateInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { PageHeading } from '@/shell/PageHeading'
import { dayTitle, MY_TIME_DICAS, shiftWeek } from './my-time'
import { durationError, durationText, minWorkDate, parseDuration, TIME_DESCRIPTION_MAX, TIME_DICAS } from './time'

const primaryClass = 'min-h-10 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const secondaryClass = 'min-h-10 rounded-md border border-border px-3 py-2 text-sm font-semibold'

type Dialog = 'log' | 'timer' | null

/**
 * Minhas horas (EXE-04b CA 6): a semana (seg–dom) por dia com os meus lançamentos e o total, "Lançar horas" com o projeto e a etapa sugeridos
 * pelos últimos usados, o cronômetro e a navegação entre semanas. Valores em reais só com "Ver custo e margem" (o servidor nem manda o campo).
 * `?semana=` escolhe a semana; `?lancar=<projeto>` abre "Lançar horas" (vem do "Corrigir à mão" do cronômetro).
 */
export function MyHoursPage() {
  const search = useSearch({ strict: false }) as { semana?: string; lancar?: string }
  const navigate = useNavigate()
  const query = useGetMyTimeEntries(search.semana ? { week: search.semana } : undefined)
  const timer = useGetMyTimer()
  const [dialog, setDialog] = useState<Dialog>(search.lancar ? 'log' : null)
  const go = (week: string) => void navigate({ to: '.', search: { semana: week }, replace: true } as never)

  if (query.isPending) return <><PageHeading title="Minhas horas" /><Skeleton className="h-64" /></>
  if (query.isError) {
    return (
      <>
        <PageHeading title="Minhas horas" />
        <ErrorState title="Não foi possível carregar as suas horas." message="Verifique a conexão e tente de novo." onRetry={() => query.refetch()} />
      </>
    )
  }

  const view = query.data
  const canAct = !view.linkWarning && view.targets.length > 0
  const running = !!timer.data?.timer
  const logButton = canAct ? <button type="button" className={primaryClass} onClick={() => setDialog('log')}>Lançar horas</button> : null
  return (
    <div className="space-y-4">
      <PageHeading title="Minhas horas" description="Suas horas da semana nos projetos de serviço."
        actions={<div className="flex flex-wrap gap-2">
          {canAct && !running ? <button type="button" className={secondaryClass} onClick={() => setDialog('timer')}>Iniciar cronômetro</button> : null}
          {logButton}
        </div>} />
      {view.linkWarning ? <p role="status" className="rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">{view.linkWarning}</p> : null}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <button type="button" className={secondaryClass} onClick={() => go(shiftWeek(view.weekStart, -1))}>Semana anterior</button>
          <span className="text-sm font-semibold tabular-nums">{formatDate(view.weekStart)} a {formatDate(view.weekEnd)}</span>
          <button type="button" className={secondaryClass} disabled={view.weekEnd >= view.today} onClick={() => go(shiftWeek(view.weekStart, 1))}>Próxima semana</button>
        </div>
        <p className="text-sm tabular-nums">
          Total da semana: <b>{durationText(view.totalMinutes)}</b>
          {view.amount !== undefined && view.amount !== null ? <> · <Money value={view.amount} /></> : null}
        </p>
      </div>
      {view.totalMinutes === 0
        ? <EmptyState title="Nenhuma hora lançada nesta semana." description={canAct ? 'Lance as horas trabalhadas ou ligue o cronômetro na etapa.' : undefined} action={logButton ?? undefined} />
        : <Week view={view} />}
      {dialog === 'log' ? <LogDialog view={view} preferredProject={search.lancar} open onOpenChange={(o) => { if (!o) setDialog(null) }} /> : null}
      {dialog === 'timer' ? <TimerDialog view={view} open onOpenChange={(o) => { if (!o) setDialog(null) }} /> : null}
    </div>
  )
}

/** A semana por dia: no celular, uma lista; dia sem lançamento só mostra o título. */
function Week({ view }: { view: MyWeekView }) {
  return (
    <ul className="space-y-2" aria-label="Dias da semana">
      {view.days.map((d) => (
        <li key={d.date} className={cn('rounded-md border border-border bg-card p-3', d.date === view.today && 'border-primary')}>
          <div className="flex items-center justify-between text-sm">
            <b>{dayTitle(d.date)}{d.date === view.today ? ' · hoje' : ''}</b>
            <span className="tabular-nums text-muted-foreground">{d.minutes > 0 ? durationText(d.minutes) : '—'}</span>
          </div>
          {d.entries.length > 0 ? (
            <ul className="mt-2 divide-y divide-border text-sm">
              {d.entries.map((e) => (
                <li key={e.id} className="flex flex-wrap items-start justify-between gap-2 py-2">
                  <span className="min-w-0">
                    <Link to="/app/projetos/$id" params={{ id: e.projectId }} search={{ aba: 'horas' } as never} className="font-semibold text-primary hover:underline">{e.projectNumber}</Link>
                    {' '}{e.projectName} · Etapa {e.stageCode} {e.stageName}
                    {e.origin === 'Timer' ? <span className="ml-2 text-xs text-muted-foreground">Cronômetro</span> : null}
                    {e.description ? <span className="block text-muted-foreground">{e.description}</span> : null}
                  </span>
                  <span className="inline-flex items-center gap-2 tabular-nums">
                    {durationText(e.minutes)}
                    {e.amount !== undefined && e.amount !== null ? <Money value={e.amount} /> : null}
                    {e.costMissing ? <span className="inline-flex items-center"><StatusChip tone="warn">Sem custo-hora</StatusChip><Dica nome="Sem custo-hora" texto={TIME_DICAS.semCusto} /></span> : null}
                  </span>
                </li>
              ))}
            </ul>
          ) : null}
        </li>
      ))}
    </ul>
  )
}

/** Opções do diálogo: as sugestões (últimos usados) primeiro, depois as demais etapas que aceitam horas. */
function targetOptions(view: MyWeekView): TimeTarget[] {
  const suggested = new Set(view.suggestions.map((s) => s.stageId))
  return [...view.suggestions, ...view.targets.filter((t) => !suggested.has(t.stageId))]
}

function TargetField({ view, value, onChange, error }: { view: MyWeekView; value: string; onChange: (stageId: string) => void; error?: string }) {
  const suggested = new Set(view.suggestions.map((s) => s.stageId))
  return (
    <Field label="Projeto e etapa" required error={error} hint={view.suggestions.length > 0 ? 'Os últimos que você usou vêm primeiro.' : undefined}>
      {(f) => (
        <select {...f} value={value} onChange={(e) => onChange(e.target.value)} className={inputClass}>
          {targetOptions(view).map((t) => (
            <option key={t.stageId} value={t.stageId}>{t.projectNumber} {t.projectName} · Etapa {t.stageCode} {t.stageName}{suggested.has(t.stageId) ? ' (recente)' : ''}</option>
          ))}
        </select>
      )}
    </Field>
  )
}

function useRefresh() {
  const client = useQueryClient()
  return async () => {
    await client.invalidateQueries({ queryKey: getGetMyTimeEntriesQueryKey() })
    await client.invalidateQueries({ queryKey: getGetMyTimerQueryKey() })
  }
}

function initialTarget(view: MyWeekView, preferredProject?: string): string {
  const options = targetOptions(view)
  return (options.find((t) => t.projectId === preferredProject) ?? options[0])?.stageId ?? ''
}

/** "Lançar horas" (CA 6): projeto e etapa sugeridos pelos últimos usados, o dia (hoje), a duração e o que foi feito. */
function LogDialog({ view, preferredProject, open, onOpenChange }: { view: MyWeekView; preferredProject?: string; open: boolean; onOpenChange: (o: boolean) => void }) {
  const [stageId, setStageId] = useState('')
  const [date, setDate] = useState(view.today)
  const [duration, setDuration] = useState('')
  const [description, setDescription] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const idempotency = useIdempotencyKey()
  const refresh = useRefresh()
  const minDate = minWorkDate(view.today, view.retroactiveDays)
  const minutes = parseDuration(duration)

  const confirm = async () => {
    const local: Record<string, string> = {}
    if (!stageId) local.stageId = 'Escolha o projeto e a etapa.'
    if (!date || date > view.today || date < minDate) local.workDate = `Lance horas de ${formatDate(minDate)} até hoje.`
    const problem = durationError(minutes)
    if (problem) local.minutes = problem
    if (Object.keys(local).length > 0) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: Object.fromEntries(Object.entries(local).map(([k, v]) => [k, [v]])) })
    const target = view.targets.find((t) => t.stageId === stageId) ?? view.suggestions.find((t) => t.stageId === stageId)
    await logProjectTime(target!.projectId, { stageId, workDate: date, minutes: minutes!, description: description.trim() || null }, idempotency.options)
    idempotency.renew()
    await refresh()
  }

  return (
    <ConfirmDialog size="lg" open={open} onOpenChange={onOpenChange} verb="Lançar horas" done="Horas lançadas" title="Lançar horas"
      onOpen={() => { setStageId(initialTarget(view, preferredProject)); setDate(view.today); setDuration(''); setDescription(''); setErrors({}) }}
      onConfirm={confirm} onFieldErrors={(e) => { setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, m]) => [k, m[0] ?? e.message]))); return true }} onReload={refresh}>
      <TargetField view={view} value={stageId} onChange={(v) => { setStageId(v); setErrors({}) }} error={errors.stageId} />
      <Field label="Dia" dica={TIME_DICAS.retroativo} required error={errors.workDate} hint={`De ${formatDate(minDate)} até hoje.`}>
        {(f) => <DateInput {...f} value={date} onChange={(v) => { setDate(v); setErrors({}) }} className={inputClass} />}
      </Field>
      <Field label="Duração" required error={errors.minutes} hint="Ex.: 1:30, 1,5 ou 45min.">
        {(f) => <input {...f} value={duration} inputMode="decimal" onChange={(e) => { setDuration(e.target.value); setErrors({}) }} className={cn(inputClass, 'tabular-nums')} autoComplete="off" />}
      </Field>
      <Field label="O que foi feito" error={errors.description}>
        {(f) => <textarea {...f} value={description} maxLength={TIME_DESCRIPTION_MAX} onChange={(e) => setDescription(e.target.value)} rows={3} className={inputClass} />}
      </Field>
    </ConfirmDialog>
  )
}

/** "Iniciar cronômetro" (CA 1): só a etapa; o início é o relógio do servidor. */
function TimerDialog({ view, open, onOpenChange }: { view: MyWeekView; open: boolean; onOpenChange: (o: boolean) => void }) {
  const [stageId, setStageId] = useState('')
  const idempotency = useIdempotencyKey()
  const refresh = useRefresh()
  const confirm = async () => {
    const target = targetOptions(view).find((t) => t.stageId === stageId)
    if (!target) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: { stageId: ['Escolha o projeto e a etapa.'] } })
    await startMyTimer({ projectId: target.projectId, stageId }, idempotency.options)
    idempotency.renew()
    await refresh()
  }

  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} verb="Iniciar cronômetro" done="Cronômetro iniciado" title="Iniciar cronômetro"
      description={MY_TIME_DICAS.cronometro} onOpen={() => setStageId(initialTarget(view))} onConfirm={confirm} onReload={refresh}>
      <TargetField view={view} value={stageId} onChange={setStageId} />
    </ConfirmDialog>
  )
}
