import type { MilestoneStageOption, MilestoneTrigger, QuoteMilestoneInput, QuoteMilestoneView, TriggerEvent } from '@/api/generated/model'

export const EVENTS: { value: NonNullable<TriggerEvent>; label: string }[] = [
  { value: 'Signature', label: 'Assinatura do contrato' },
  { value: 'FabricationDone', label: 'Fabricação concluída' },
  { value: 'Delivered', label: 'Entrega' },
  { value: 'TechnicalAcceptance', label: 'Aceite técnico' },
]

/** Marco antigo "fabricação concluída" no projeto de serviço (EXE-01b CA 15), espelho de MilestoneEventLabels.ServiceCompat. */
export const SERVICE_COMPAT_LABEL = 'Conclusão da execução (antes: Fabricação concluída)'

/** Opção do marco por etapa (EXE-05a), só no projeto de serviço; a etapa vai num campo ao lado. */
export const STAGE_EVENT = { value: 'StageCompleted' as NonNullable<TriggerEvent>, label: 'Ao concluir a etapa…' }

/** Dica do "Ao concluir a etapa" (EXE-05a). */
export const STAGE_DICA = 'A parcela fica prevista e é liberada para cobrança quando a etapa escolhida for concluída no projeto. Só etapas de Execução; entrega e aceite do cliente têm gatilhos próprios.'

/** "etapa K — Kickoff" (sem o nome, "etapa K"); espelho de MilestoneEventLabels.Stage. */
export const stageText = (code?: string | null, name?: string | null) => (name ? `etapa ${code ?? ''} — ${name}` : `etapa ${code ?? ''}`.trim())

/** Etapas de Execução (as únicas que servem de gatilho). */
export const executionStages = (stages?: MilestoneStageOption[] | null) => (stages ?? []).filter((s) => s.role === 'Execution')

/** Rótulo do gatilho pelo tipo (EXE-01b CA 15): no serviço, "Aceite do cliente" e o marco antigo como "Conclusão da execução (antes: …)"; EXE-05a: "Ao concluir a etapa K — Kickoff". */
export function eventLabel(event: string | null | undefined, kind?: string | null, stageCode?: string | null, stageName?: string | null): string {
  if (event === 'StageCompleted') return `Ao concluir a ${stageText(stageCode, stageName)}`
  if (kind === 'Service') {
    if (event === 'TechnicalAcceptance') return 'Aceite do cliente'
    if (event === 'FabricationDone') return SERVICE_COMPAT_LABEL
  }
  return EVENTS.find((e) => e.value === event)?.label ?? event ?? ''
}

/** Gatilhos oferecidos pelo tipo (EXE-01b CA 15): no serviço, "Fabricação concluída" não é oferecido (o marco já gravado continua aparecendo). */
/** EXE-05a: "Ao concluir a etapa…" só no serviço (na fabricação o servidor recusa); o marco já gravado continua aparecendo. */
export function eventsFor(kind?: string | null, keep?: string | null): { value: NonNullable<TriggerEvent>; label: string }[] {
  if (kind !== 'Service') return keep === 'StageCompleted' ? [...EVENTS, STAGE_EVENT] : EVENTS
  return [...EVENTS.filter((e) => e.value !== 'FabricationDone' || keep === 'FabricationDone').map((e) => ({ ...e, label: eventLabel(e.value, kind) })), STAGE_EVENT]
}

export interface MilestoneDraft { description: string; percent: string | null; trigger: MilestoneTrigger; triggerEvent: NonNullable<TriggerEvent>; dueDate: string; days: string; stageCode: string }

export const emptyMilestone = (): MilestoneDraft => ({ description: '', percent: null, trigger: 'Event', triggerEvent: 'Signature', dueDate: '', days: '0', stageCode: '' })

export const fromView = (m: QuoteMilestoneView | QuoteMilestoneInput): MilestoneDraft => ({
  description: m.description, percent: String(m.percent), trigger: m.trigger, triggerEvent: m.triggerEvent ?? 'Signature', dueDate: m.dueDate ?? '', days: String(m.daysAfterEvent ?? 0),
  stageCode: m.triggerStageCode ?? '',
})

export const toInput = (m: MilestoneDraft): QuoteMilestoneInput => ({
  description: m.description.trim(), percent: m.percent ? Number(m.percent) : 0, trigger: m.trigger, triggerEvent: m.trigger === 'Event' ? m.triggerEvent : null,
  dueDate: m.trigger === 'Date' ? m.dueDate || null : null, daysAfterEvent: m.trigger === 'Event' ? Number(m.days || 0) : null,
  triggerStageCode: m.trigger === 'Event' && m.triggerEvent === 'StageCompleted' ? m.stageCode || null : null,
})

const round4 = (v: number) => Math.round(v * 10000) / 10000

/** Valores dos marcos como o servidor (PercentSplit): cada um pelo %, o último absorve os centavos quando fecha 100%. */
export function amounts(total: number, percents: number[]) {
  const sum = round4(percents.reduce((a, b) => a + b, 0))
  let allocated = 0
  return percents.map((p, i) => {
    const value = i === percents.length - 1 && sum === 100 ? Math.round((total - allocated) * 100) / 100 : Math.round(total * p) / 100
    allocated += value
    return value
  })
}

/** "Dividir igualmente": 4 casas, o último absorve a diferença. */
export function equalPercents(count: number) {
  if (count <= 0) return []
  const each = Math.floor((100 / count) * 10000) / 10000
  return [...Array.from({ length: count - 1 }, () => each), round4(100 - each * (count - 1))]
}

/** O que falta para 100% ("Faltam 10,00%" ou "Passou 5,00%"), ou null quando fecha. */
export function remaining(percents: number[]) {
  const diff = round4(100 - percents.reduce((a, b) => a + b, 0))
  if (diff === 0) return null
  const fmt = Math.abs(diff).toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 4 })
  return diff > 0 ? `Faltam ${fmt}%` : `Passou ${fmt}%`
}
