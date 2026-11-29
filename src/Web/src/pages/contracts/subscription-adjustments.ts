import type { SubscriptionAdjustmentView } from '@/api/generated/model'

/** Dicas do reajuste anual (REC-01d): índice, aniversário e vigência. */
export const ADJUSTMENT_DICAS = {
  indice: 'IPCA ou IGP-M dos 12 meses anteriores ao mês da proposta, buscados no Banco Central e somados de forma composta. No % fixo, vale o percentual do contrato.',
  aniversario: 'Conta da data-base do contrato (o dia em que a assinatura começou), ano a ano. A proposta aparece 30 dias antes.',
  vigencia: 'O novo valor vale a partir da primeira mensalidade ainda não emitida que vença pelo menos 30 dias depois do aviso ao cliente. Mensalidade já emitida não muda.',
} as const

export const TYPED_WORD = 'CONFIRMAR'

const MONTHS = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']

/** "2027-01-01" → "jan/2027" (o mesmo texto do servidor). */
export function adjustmentMonth(value: string): string {
  const [y, m] = value.split('-')
  return `${MONTHS[Number(m) - 1]}/${y}`
}

export const INDEX_LABEL: Record<string, string> = { Ipca: 'IPCA', IgpM: 'IGP-M', Fixed: '% fixo', None: 'sem reajuste' }

export function isOpen(a: Pick<SubscriptionAdjustmentView, 'status'>): boolean {
  return a.status === 'Pending' || a.status === 'Overdue'
}

/** Mesmo arredondamento do servidor: 2 casas, meio para cima. */
export function newAmount(old: number, pct: number): number {
  return Math.round((old * (1 + pct / 100) + Number.EPSILON) * 100) / 100
}

/** Lê "4,30" ou "4.30"; vazio ou inválido = null. */
export function parsePct(text: string): number | null {
  const t = text.trim().replace(',', '.')
  if (!t || !/^-?\d+(\.\d{1,2})?$/.test(t)) return null
  return Number(t)
}

export interface AdjustmentDraft { pct: string; reason: string; typed: string }

export function initialAdjustmentDraft(a: SubscriptionAdjustmentView): AdjustmentDraft {
  return { pct: a.computedPct === null || a.computedPct === undefined ? '' : a.computedPct.toFixed(2).replace('.', ','), reason: '', typed: '' }
}

/** O que a tela pede antes de confirmar (CA 4), espelhando a regra do servidor. */
export function adjustmentDraftState(a: SubscriptionAdjustmentView, d: AdjustmentDraft) {
  const pct = parsePct(d.pct)
  const differs = pct !== null && pct !== (a.computedPct ?? null)
  const needsReason = pct !== null && (a.computedPct === null || a.computedPct === undefined || differs)
  const needsTyped = pct !== null && pct > a.typedThreshold
  const errors: Record<string, string> = {}
  if (pct === null) errors.pct = 'Informe o percentual, com até 2 casas.'
  else if (pct < 0 && (a.noDeflation || (a.computedPct ?? 0) >= 0)) errors.pct = 'Reajuste negativo só quando o índice do ano foi negativo e o contrato permite deflação.'
  if (needsReason && !d.reason.trim()) errors.reason = a.computedPct === null || a.computedPct === undefined ? 'Informe o motivo: o índice não chegou e o percentual foi digitado.' : 'Informe o motivo: o percentual é diferente do índice.'
  if (needsTyped && d.typed.trim() !== TYPED_WORD) errors.typed = `Percentual fora do comum. Digite ${TYPED_WORD} para seguir.`
  return { pct, needsReason, needsTyped, errors, preview: pct === null ? null : newAmount(a.oldAmount, pct) }
}
