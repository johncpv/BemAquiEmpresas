import type { MilestoneRemapAction, QuoteAffectedMilestone, QuoteExecutionView, QuoteMilestoneRemap } from '@/api/generated/model'

/** Aviso do custo na mão de obra pelas etapas (EXE-05b CA 7). */
export const LABOR_COST_NOTICE = 'O orçado usa o custo-hora de hoje. O realizado usa o custo do dia em que as horas forem lançadas.'

/** Dica de "Horas por unidade" (EXE-05b). */
export const HOURS_PER_UNIT_DICA = 'Horas de cada etapa para uma unidade do item. A quantidade do item multiplica, como toda a composição de custo.'

/** Texto quando não há modelo de etapas (EXE-05b, estado vazio). */
export const NO_TEMPLATE_TEXT = 'Nenhum modelo de etapas. Os marcos usam entrega e aceite.'

export const kindName = (kind?: string | null) => (kind === 'Service' ? 'Serviço' : 'Fabricação')

/**
 * "O tipo mudou para {tipo} porque {motivo}." (EXE-05b CA 1): compara o tipo visto antes (guardado por orçamento) com o atual. Sem tipo anterior,
 * nada a avisar.
 */
export function kindChangeNotice(previous: string | null | undefined, view: Pick<QuoteExecutionView, 'kind' | 'kindReason'>): string | null {
  if (!previous || previous === view.kind) return null
  return `O tipo mudou para ${kindName(view.kind)} porque ${view.kindReason}.`
}

/** Escolha em edição de um marco afetado: a ação e, conforme ela, a etapa ou a data. */
export interface RemapDraft {
  action?: MilestoneRemapAction
  stageCode?: string
  dueDate?: string
}

export const REMAP_OPTIONS: { value: MilestoneRemapAction; label: string }[] = [
  { value: 'Stage', label: 'Outra etapa do modelo novo' },
  { value: 'Delivered', label: 'Na entrega' },
  { value: 'TechnicalAcceptance', label: 'No aceite do cliente' },
  { value: 'Date', label: 'Numa data' },
  { value: 'Remove', label: 'Remover o marco' },
]

/** Escolha completa: ação escolhida e, na etapa, a letra; na data, o dia (EXE-05b CA 3: nunca troca sozinho). */
export function remapComplete(draft: RemapDraft | undefined): boolean {
  if (!draft?.action) return false
  if (draft.action === 'Stage') return !!draft.stageCode
  if (draft.action === 'Date') return !!draft.dueDate
  return true
}

/** Marcos afetados ainda sem escolha completa. */
export const pendingRemaps = (affected: QuoteAffectedMilestone[], drafts: Record<string, RemapDraft>) => affected.filter((m) => !remapComplete(drafts[m.id]))

/** Escolhas para a API, na ordem dos afetados. */
export function remapInput(affected: QuoteAffectedMilestone[], drafts: Record<string, RemapDraft>): QuoteMilestoneRemap[] {
  return affected.map((m) => {
    const d = drafts[m.id] ?? {}
    return { milestoneId: m.id, action: d.action ?? 'Remove', stageCode: d.action === 'Stage' ? d.stageCode ?? null : null, dueDate: d.action === 'Date' ? d.dueDate ?? null : null }
  })
}
