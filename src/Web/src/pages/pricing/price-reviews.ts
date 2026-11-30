import type { PriceReviewReason, PriceReviewView } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'

export const REVIEWS_PATH = '/app/precificacao/revisar'

/** Motivo (PRC-05 CA 7), do mais grave ao menos grave, com o tom do chip. */
export const REASONS: readonly { value: PriceReviewReason; label: string; tone: StatusTone }[] = [
  { value: 'BelowMinimum', label: 'Abaixo do mínimo', tone: 'crit' },
  { value: 'BelowTarget', label: 'Margem abaixo da meta', tone: 'warn' },
  { value: 'SuggestedChanged', label: 'Sugerido mudou', tone: 'info' },
]

export const reasonOf = (value: PriceReviewReason) => REASONS.find((r) => r.value === value) ?? REASONS[2]

/** Variação do sugerido em % (1 casa), ou nulo sem os dois valores. */
export function changePct(previous: number | null | undefined, current: number | null | undefined): number | null {
  if (previous === null || previous === undefined || previous <= 0 || current === null || current === undefined) return null
  return Math.round(((current - previous) / previous) * 1000) / 10
}

/** Prévia do lote (CA 11): quantos, soma do preço atual e do sugerido e a menor margem antes e depois (o servidor já mandou as margens). */
export interface BatchPreview {
  count: number
  currentTotal: number
  suggestedTotal: number
  worstMarginBefore: number | null
  worstMarginAfter: number | null
}

export function previewOf(rows: readonly PriceReviewView[]): BatchPreview {
  const applicable = rows.filter((r) => r.canApply)
  const min = (values: (number | null | undefined)[]) => {
    const present = values.filter((v): v is number => v !== null && v !== undefined)
    return present.length ? Math.min(...present) : null
  }
  return {
    count: applicable.length,
    currentTotal: applicable.reduce((s, r) => s + (r.listPrice ?? 0), 0),
    suggestedTotal: applicable.reduce((s, r) => s + (r.suggestedPrice ?? 0), 0),
    worstMarginBefore: min(applicable.map((r) => r.marginAtListPrice)),
    worstMarginAfter: min(applicable.map((r) => r.marginAtSuggestedPrice)),
  }
}

/** O que vai no corpo do "Aplicar": o sugerido e o preço que a pessoa viu (o servidor confere, 409 se mudou). */
export const applyItemsOf = (rows: readonly PriceReviewView[]) =>
  rows.filter((r) => r.canApply && r.suggestedPrice !== null && r.suggestedPrice !== undefined)
    .map((r) => ({ reviewId: r.id, expectedSuggestedPrice: r.suggestedPrice as number, expectedListPrice: r.listPrice ?? null }))

/** Texto do resultado com o mesmo verbo ("Aplicados", "Mantidos"). */
export const doneText = (verb: 'apply' | 'keep', count: number) =>
  verb === 'apply'
    ? (count === 1 ? '1 preço aplicado na tabela.' : `${count} preços aplicados na tabela.`)
    : (count === 1 ? '1 preço mantido.' : `${count} preços mantidos.`)
