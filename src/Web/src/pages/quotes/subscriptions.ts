import type { AdjustmentIndex, FirstMonthMode, QuoteSubscriptionView, SubscriptionStartMode, SubscriptionStatus } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'

/** REC-01a: rótulos e regras da tela "Condições da assinatura" (o servidor valida de novo; aqui é para o erro aparecer no campo antes). */

export const START_MODES: readonly { value: SubscriptionStartMode; label: string }[] = [
  { value: 'Approval', label: 'Na aprovação' },
  { value: 'Date', label: 'Numa data' },
  { value: 'Event', label: 'Num evento do projeto' },
]

export const START_EVENTS = [
  { value: 'Delivered', label: 'Entrega do projeto' },
  { value: 'TechnicalAcceptance', label: 'Aceite do projeto' },
  { value: 'StageCompleted', label: 'Conclusão de uma etapa' },
] as const

export const FIRST_MONTH: readonly { value: FirstMonthMode; label: string }[] = [
  { value: 'Full', label: 'Cheio' },
  { value: 'Prorated', label: 'Proporcional aos dias' },
]

export const ADJUSTMENTS: readonly { value: AdjustmentIndex; label: string }[] = [
  { value: 'Ipca', label: 'IPCA' },
  { value: 'IgpM', label: 'IGP-M' },
  { value: 'Fixed', label: '% fixo' },
  { value: 'None', label: 'Sem reajuste' },
]

export const SUBSCRIPTION_STATUS: Record<SubscriptionStatus, { label: string; tone: StatusTone }> = {
  Scheduled: { label: 'Agendada', tone: 'info' },
  Active: { label: 'Ativa', tone: 'ok' },
  Suspended: { label: 'Suspensa', tone: 'warn' },
  Cancelled: { label: 'Cancelada', tone: 'neutral' },
  Ended: { label: 'Encerrada', tone: 'neutral' },
}

export const SUBSCRIPTION_DICAS = {
  carencia: 'Meses no começo da assinatura em que a mensalidade não é cobrada. Conta dentro da fidelidade.',
  proporcional: 'Proporcional: o 1º mês cobra só os dias desde o início até o vencimento. Cheio: cobra a mensalidade inteira.',
  multa: 'Percentual das mensalidades que faltam para completar a fidelidade, cobrado se o cliente cancelar antes. A confirmar com o jurídico.',
  vencimento: 'De 1 a 28, para existir em todo mês (fevereiro inclusive).',
} as const

export interface TermsDraft {
  monthlyAmount: string | null
  dueDay: string
  startMode: SubscriptionStartMode
  startDate: string
  triggerEvent: string
  triggerStageCode: string
  fidelityMonths: string
  freeMonths: string
  firstMonthMode: FirstMonthMode
  adjustmentIndex: AdjustmentIndex
  adjustmentFixedPct: string | null
  earlyCancelFeePct: string | null
  noticeDays: string
}

export const toDraft = (v: QuoteSubscriptionView): TermsDraft => ({
  monthlyAmount: String(v.monthlyAmount), dueDay: String(v.dueDay), startMode: v.startMode, startDate: v.startDate ?? '', triggerEvent: v.triggerEvent ?? '',
  triggerStageCode: v.triggerStageCode ?? '', fidelityMonths: String(v.fidelityMonths), freeMonths: String(v.freeMonths), firstMonthMode: v.firstMonthMode,
  adjustmentIndex: v.adjustmentIndex, adjustmentFixedPct: v.adjustmentFixedPct === null || v.adjustmentFixedPct === undefined ? null : String(v.adjustmentFixedPct),
  earlyCancelFeePct: v.earlyCancelFeePct === null || v.earlyCancelFeePct === undefined ? null : String(v.earlyCancelFeePct), noticeDays: String(v.noticeDays),
})

const int = (s: string) => (/^-?\d+$/.test(s.trim()) ? Number(s) : NaN)
const num = (s: string | null) => (s === null || s.trim() === '' ? null : Number(s))

/** Erros por campo, em PT-BR, com as mesmas regras do servidor (CA 3). Vazio = pode salvar. */
export function termsErrors(d: TermsDraft, hasProject: boolean, today: string): Record<string, string> {
  const e: Record<string, string> = {}
  const monthly = num(d.monthlyAmount)
  if (monthly === null || !(monthly > 0)) e.monthlyAmount = 'Informe a mensalidade, maior que zero.'
  const day = int(d.dueDay)
  if (!(day >= 1 && day <= 28)) e.dueDay = 'O dia de vencimento vai de 1 a 28.'
  if (d.startMode === 'Date' && (!d.startDate || d.startDate < today)) e.startDate = d.startDate ? 'A data de início não pode ser no passado.' : 'Informe a data de início.'
  if (d.startMode === 'Event') {
    if (!hasProject) e.startMode = 'Início por evento só quando o orçamento tem projeto (itens além do plano).'
    else if (!d.triggerEvent) e.triggerEvent = 'Escolha o evento.'
    else if (d.triggerEvent === 'StageCompleted' && !d.triggerStageCode) e.triggerStageCode = 'Escolha a etapa.'
  }
  const fidelity = int(d.fidelityMonths)
  if (!(fidelity >= 0 && fidelity <= 60)) e.fidelityMonths = 'A fidelidade vai de 0 a 60 meses.'
  const free = int(d.freeMonths)
  if (!(free >= 0 && free <= (Number.isNaN(fidelity) ? 0 : fidelity))) e.freeMonths = 'Os meses de carência vão de 0 até a fidelidade.'
  const fixed = num(d.adjustmentFixedPct)
  if (d.adjustmentIndex === 'Fixed' && !(fixed !== null && fixed > 0 && fixed <= 100)) e.adjustmentFixedPct = 'Informe o % fixo de reajuste.'
  const fee = num(d.earlyCancelFeePct)
  if (fidelity > 0 && fee === null) e.earlyCancelFeePct = 'Com fidelidade, informe a multa de rescisão (%).'
  else if (fee !== null && !(fee >= 0 && fee <= 100)) e.earlyCancelFeePct = 'A multa de rescisão vai de 0% a 100%.'
  const notice = int(d.noticeDays)
  if (!(notice >= 0 && notice <= 365)) e.noticeDays = 'O aviso prévio vai de 0 a 365 dias.'
  return e
}

/** Corpo do PUT (campos que não valem no modo vão nulos). */
export const termsBody = (d: TermsDraft, version: number) => ({
  monthlyAmount: num(d.monthlyAmount) ?? 0, dueDay: int(d.dueDay), startMode: d.startMode, startDate: d.startMode === 'Date' ? d.startDate || null : null,
  triggerEvent: d.startMode === 'Event' && d.triggerEvent ? (d.triggerEvent as QuoteSubscriptionView['triggerEvent']) : null,
  triggerStageCode: d.startMode === 'Event' && d.triggerEvent === 'StageCompleted' ? d.triggerStageCode || null : null,
  fidelityMonths: int(d.fidelityMonths), freeMonths: int(d.freeMonths), firstMonthMode: d.firstMonthMode, adjustmentIndex: d.adjustmentIndex,
  adjustmentFixedPct: d.adjustmentIndex === 'Fixed' ? num(d.adjustmentFixedPct) : null, earlyCancelFeePct: num(d.earlyCancelFeePct), noticeDays: int(d.noticeDays), version,
})

/** Rodapé (CA 4): "à vista/marcos" e "mensalidade" em linhas separadas, nunca somados. */
export const totalsLines = (totalPrice: number, monthlyTotal: number | undefined) =>
  monthlyTotal && monthlyTotal > 0
    ? [{ label: 'À vista/marcos', value: totalPrice }, { label: 'Mensalidade', value: monthlyTotal }]
    : [{ label: 'Preço total', value: totalPrice }]
