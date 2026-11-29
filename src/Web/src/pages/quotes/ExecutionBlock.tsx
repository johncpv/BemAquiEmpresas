import { Link } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import { changeQuoteTemplate, fillQuoteLaborFromStages, previewQuoteTemplateChange, useGetQuoteExecution } from '@/api/generated/bemaqui'
import type { QuoteDetail, QuoteExecutionView, QuoteMilestoneInput, QuoteTemplateChangePreview } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { DateInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { HOURS_PER_UNIT_DICA, kindChangeNotice, kindName, LABOR_COST_NOTICE, NO_TEMPLATE_TEXT, pendingRemaps, REMAP_OPTIONS, type RemapDraft, remapInput } from './execution'
import { eventLabel } from './milestones'

const KIND_KEY = (id: string) => `bq-quote-kind-${id}`
const button = 'rounded-md border border-border px-3 py-1.5 text-sm font-semibold disabled:opacity-50'

function readKind(id: string): string | null {
  try {
    return window.sessionStorage.getItem(KIND_KEY(id))
  } catch {
    return null
  }
}

function writeKind(id: string, kind: string) {
  try {
    window.sessionStorage.setItem(KIND_KEY(id), kind)
  } catch {
    // Sem armazenamento (janela privada): o aviso só não aparece.
  }
}

interface Props {
  quote: QuoteDetail
  editable: boolean
  /** Quantos marcos o editor tem agora (para "Substituir {n} marcos?"). */
  currentRows: { description: string; percent: string | null }[]
  /** Preencher marcos pelo modelo: troca as linhas do editor (grava no "Salvar condições"). */
  onFillMilestones: (list: QuoteMilestoneInput[]) => void
  refresh: () => Promise<void>
}

/** Bloco "Como será executado" (EXE-05b): tipo calculado, modelo de etapas sugerido e trocável, preencher marcos e mão de obra pelas etapas. */
export function ExecutionBlock(props: Props) {
  const query = useGetQuoteExecution(props.quote.id)
  if (query.isPending) return <Skeleton className="h-24" />
  if (query.isError) return <ErrorState title="Não foi possível carregar como será executado." onRetry={() => query.refetch()} />
  // Sem o perfil Serviços (Konebras), o orçamento segue como antes: nada aparece.
  if (!query.data.released) return null
  return <ExecutionContent {...props} view={query.data} refresh={async () => { await query.refetch(); await props.refresh() }} />
}

function ExecutionContent({ quote, editable, currentRows, onFillMilestones, refresh, view }: Props & { view: QuoteExecutionView }) {
  const canProjects = useCan('projects.edit')
  const canCost = useCan('quotes.view_cost')
  const canHr = useCan('hr.edit')
  const [notice] = useState(() => kindChangeNotice(readKind(quote.id), view))
  const [change, setChange] = useState<string | null>(null)
  const [pick, setPick] = useState('')
  useEffect(() => writeKind(quote.id, view.kind), [quote.id, view.kind])
  const template = view.template
  const service = view.kind === 'Service'
  const suggestedOther = view.suggested && template && view.suggested.id !== template.id ? view.suggested : null
  const items = quote.items.filter((i) => i.kind === 'Service' && !i.isSubscription)

  return (
    <section aria-labelledby="como-sera-executado" className="space-y-3 rounded-md border border-border bg-card p-4">
      <h3 id="como-sera-executado" className="font-semibold">Como será executado</h3>
      <p className="flex flex-wrap items-center gap-2 text-sm">
        Tipo <StatusChip tone="info">{kindName(view.kind)}</StatusChip>
        <span className="text-muted-foreground">porque {view.kindReason}.</span>
        <Dica nome="Tipo do projeto" texto="Calculado pelos itens: só itens de serviço viram projeto de serviço, com etapas. Não é editável; muda sozinho quando os itens mudam." />
      </p>
      {notice ? <p role="status" className="rounded-md border border-l-4 border-info-soft border-l-info bg-info-soft px-3 py-2 text-sm text-info-ink">{notice}</p> : null}
      {!service ? <p className="text-sm text-muted-foreground">Na fabricação, as etapas vêm do roteiro da OS.</p> : null}
      {service && !view.hasProject ? <p className="text-sm text-muted-foreground">Só planos de assinatura: não há projeto a executar.</p> : null}
      {service && view.hasProject && !template ? (
        <div className="rounded-md border border-dashed border-border px-3 py-4 text-sm">
          <p>{NO_TEMPLATE_TEXT}</p>
          {canProjects ? <Link to={'/app/projetos/modelos/novo' as never} className="mt-2 inline-block font-semibold text-primary hover:underline">Criar modelo</Link> : null}
        </div>
      ) : null}
      {service && template ? (
        <>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <span className="font-semibold">{template.name}</span>
            <span className="text-muted-foreground tabular-nums">rev. {template.revision}</span>
            <StatusChip tone={view.chosen ? 'ok' : 'neutral'}>{view.chosen ? 'Escolhido' : 'Sugerido pelos itens'}</StatusChip>
            {!template.isActive ? <StatusChip tone="warn">Inativo</StatusChip> : null}
          </div>
          {view.revisionChanged ? (
            <p role="alert" className="rounded-md border border-l-4 border-warn-soft border-l-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
              O modelo mudou depois da escolha. Revise os marcos por etapa antes de aprovar.
              {editable ? <button type="button" onClick={() => setChange(template.id)} className="ml-2 font-semibold underline">Revisar os marcos</button> : null}
            </p>
          ) : null}
          {suggestedOther ? (
            <p className="text-sm text-muted-foreground">
              Os itens agora sugerem o modelo {suggestedOther.name}.
              {editable ? <button type="button" onClick={() => setChange(suggestedOther.id)} className="ml-2 font-semibold text-primary underline">Usar o sugerido</button> : null}
            </p>
          ) : null}
          <ol className="grid gap-1 text-sm sm:grid-cols-2">
            {template.steps.map((s) => (
              <li key={s.code} className="flex items-center gap-2">
                <span className="inline-flex size-6 items-center justify-center rounded bg-rail font-bold text-warn tabular-nums">{s.code}</span>
                <span>{s.name}</span>
                <span className="ml-auto text-xs text-muted-foreground tabular-nums">{Number(s.standardHoursPerUnit).toLocaleString('pt-BR')} h/un.{s.positionName ? ` · ${s.positionName}` : ''}</span>
              </li>
            ))}
          </ol>
          <p className="flex items-center text-xs text-muted-foreground">Horas por unidade<Dica nome="Horas por unidade" texto={HOURS_PER_UNIT_DICA} /></p>
        </>
      ) : null}
      {service && view.hasProject && editable ? (
        <div className="flex flex-wrap items-end gap-2">
          <label className="space-y-1 text-sm font-medium">Modelo de etapas
            <select value={pick} onChange={(e) => setPick(e.target.value)} className={inputClass}>
              <option value="">Escolha</option>
              {view.templates.map((t) => <option key={t.id} value={t.id}>{t.name}{t.isDefault ? ' (padrão)' : ''}</option>)}
            </select>
          </label>
          <button type="button" disabled={!pick} onClick={() => setChange(pick)} className={button}>Trocar modelo</button>
          {template ? <FillMilestones template={template} currentRows={currentRows} onFill={onFillMilestones} /> : null}
        </div>
      ) : null}
      {service && template && editable && canCost && view.laborBlockers ? (
        <div className="space-y-2 border-t border-border pt-3">
          {view.laborBlockers.length > 0 ? (
            <ul className="space-y-1 text-sm text-warn-ink">
              {view.laborBlockers.map((b) => (
                <li key={b.message}>
                  {b.message}{' '}
                  {b.templateId && canProjects ? <Link to={'/app/projetos/modelos/$id' as never} params={{ id: b.templateId } as never} className="font-semibold underline">Abrir o modelo</Link> : null}
                  {b.positionId && canHr ? <Link to={'/app/rh/cargos' as never} className="font-semibold underline">Abrir os cargos</Link> : null}
                </li>
              ))}
            </ul>
          ) : null}
          {items.map((item) => (
            <div key={item.id} className="flex flex-wrap items-center gap-2 text-sm">
              <span className="min-w-0 flex-1 truncate">{item.description}</span>
              <ConfirmDialog verb="Preencher mão de obra" done="Mão de obra preenchida" title="Preencher mão de obra pelas etapas?"
                description={`Uma linha de mão de obra por etapa do modelo, com as horas por unidade e o custo-hora do cargo. ${LABOR_COST_NOTICE}`}
                onConfirm={async () => { await fillQuoteLaborFromStages(quote.id, item.id, { replace: false, version: quote.version }); await refresh() }}
                recovery={{ verb: 'Substituir a mão de obra', done: 'Mão de obra substituída', when: (code) => code === 'labor_exists',
                  onSelect: async () => { await fillQuoteLaborFromStages(quote.id, item.id, { replace: true, version: quote.version }); await refresh() } }}
                trigger={<button type="button" disabled={view.laborBlockers!.length > 0} title={view.laborBlockers![0]?.message} className={button}>Preencher mão de obra pelas etapas</button>} />
            </div>
          ))}
        </div>
      ) : null}
      {change ? <ChangeTemplateDialog quoteId={quote.id} version={quote.version} templateId={change} onClose={() => setChange(null)} onDone={refresh} /> : null}
    </section>
  )
}

/** "Preencher marcos pelo modelo" (CA 2): sugeridos ao lado dos atuais; só troca as linhas do editor depois de "Substituir {n} marcos?". */
function FillMilestones({ template, currentRows, onFill }: { template: NonNullable<QuoteExecutionView['template']>; currentRows: Props['currentRows']; onFill: Props['onFillMilestones'] }) {
  const n = currentRows.length
  const list = template.suggestedMilestones
  return (
    <ConfirmDialog size="lg" verb={n > 0 ? `Substituir ${n} marcos` : 'Preencher marcos'} done="Marcos preenchidos. Confira e salve as condições."
      title={n > 0 ? `Substituir ${n} marcos?` : 'Preencher os marcos pelo modelo?'}
      description="Os marcos do editor são trocados pelos sugeridos do modelo. Nada é gravado até você clicar em Salvar condições."
      preconditions={[{ ok: list.length > 0, text: 'O modelo tem marcos sugeridos.' }]}
      onConfirm={async () => onFill(list)}
      trigger={<button type="button" className={button}>Preencher marcos pelo modelo</button>}>
      <div className="mt-3 grid gap-3 text-sm sm:grid-cols-2">
        <div>
          <p className="font-semibold">Sugeridos pelo modelo</p>
          <ul className="mt-1 space-y-1">{list.map((m, i) => <li key={i} className="flex justify-between gap-2"><span>{m.description}</span><span className="tabular-nums">{Number(m.percent).toLocaleString('pt-BR')}%</span></li>)}</ul>
        </div>
        <div>
          <p className="font-semibold">Atuais</p>
          {n === 0 ? <p className="mt-1 text-muted-foreground">Nenhum marco.</p> : (
            <ul className="mt-1 space-y-1">{currentRows.map((m, i) => <li key={i} className="flex justify-between gap-2"><span>{m.description || '—'}</span><span className="tabular-nums">{m.percent || 0}%</span></li>)}</ul>
          )}
        </div>
      </div>
    </ConfirmDialog>
  )
}

/** Troca do modelo (CA 3): cada marco afetado pede uma escolha explícita, em cartões (um por marco, também no celular). */
function ChangeTemplateDialog({ quoteId, version, templateId, onClose, onDone }: { quoteId: string; version: number; templateId: string; onClose: () => void; onDone: () => Promise<void> }) {
  const [preview, setPreview] = useState<QuoteTemplateChangePreview | null>(null)
  const [failed, setFailed] = useState(false)
  const [drafts, setDrafts] = useState<Record<string, RemapDraft>>({})
  useEffect(() => {
    let alive = true
    previewQuoteTemplateChange(quoteId, templateId).then((p) => { if (alive) setPreview(p) }, () => { if (alive) setFailed(true) })
    return () => { alive = false }
  }, [quoteId, templateId])
  const affected = preview?.affected ?? []
  const stages = (preview?.template.steps ?? []).filter((s) => s.role === 'Execution')
  const set = (id: string, patch: RemapDraft) => setDrafts((d) => ({ ...d, [id]: { ...d[id], ...patch } }))
  return (
    <ConfirmDialog size="lg" open onOpenChange={(o) => { if (!o) onClose() }} verb="Trocar modelo" done="Modelo trocado"
      title={preview ? `Usar o modelo ${preview.template.name}?` : 'Trocar o modelo de etapas?'}
      description={affected.length > 0 ? 'Estes marcos apontam para etapas que o modelo novo não tem. Escolha o que fazer com cada um; nada é trocado sozinho.' : 'Nenhum marco é afetado.'}
      preconditions={[
        { ok: !!preview, text: failed ? 'Não foi possível carregar o modelo. Feche e tente de novo.' : 'Carregando o modelo.' },
        { ok: (preview?.blockedPlans.length ?? 0) === 0, text: `Mude antes o início destes planos de assinatura: ${preview?.blockedPlans.join('; ')}.` },
        { ok: pendingRemaps(affected, drafts).length === 0, text: 'Escolha o que fazer com cada marco afetado.' },
      ]}
      onConfirm={async () => { await changeQuoteTemplate(quoteId, { templateId, choices: remapInput(affected, drafts), version }); await onDone() }}>
      <ul className="mt-3 space-y-2">
        {affected.map((m) => {
          const d = drafts[m.id] ?? {}
          return (
            <li key={m.id} className="space-y-2 rounded-md border border-border p-3 text-sm">
              <p><b>{m.description}</b> · <span className="tabular-nums">{Number(m.percent).toLocaleString('pt-BR')}%</span> · {eventLabel('StageCompleted', 'Service', m.stageCode, m.stageName)}</p>
              <select aria-label={`O que fazer com ${m.description}`} value={d.action ?? ''} onChange={(e) => set(m.id, { action: (e.target.value || undefined) as RemapDraft['action'] })} className={inputClass}>
                <option value="">Escolha</option>
                {REMAP_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
              </select>
              {d.action === 'Stage' ? (
                <select aria-label="Etapa do modelo novo" value={d.stageCode ?? ''} onChange={(e) => set(m.id, { stageCode: e.target.value || undefined })} className={inputClass}>
                  <option value="">Escolha a etapa</option>
                  {stages.map((s) => <option key={s.code} value={s.code}>{s.code} — {s.name}</option>)}
                </select>
              ) : null}
              {d.action === 'Date' ? <DateInput aria-label="Data do marco" value={d.dueDate ?? ''} onChange={(v) => set(m.id, { dueDate: v || undefined })} /> : null}
            </li>
          )
        })}
      </ul>
    </ConfirmDialog>
  )
}
