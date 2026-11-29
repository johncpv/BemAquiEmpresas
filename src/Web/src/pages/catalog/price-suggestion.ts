import type { StatusTone } from '@/components/ui/status-chip'

/** O que a prévia precisa da formação de preço (CAT-08): os campos do ProductPriceSuggestionView. */
export interface SuggestionLike {
  currentPrice?: number | null
  suggestedPrice?: number | null
  minimumPrice?: number | null
  referenceCost?: number | null
  currentMarginPct?: number | null
  suggestedMarginPct?: number | null
  marginTone: 'None' | 'Ok' | 'Warn' | 'Crit'
}

/** Impacto de "Aplicar sugerido" (CA 5): preço antes e depois, diferença em R$ e na margem (pontos percentuais). */
export interface SuggestionImpact {
  from: number | null
  to: number
  priceDelta: number | null
  marginFrom: number | null
  marginTo: number | null
  marginDelta: number | null
}

const round = (value: number, places: number) => Math.round(value * 10 ** places) / 10 ** places

/** Nulo quando não há sugerido ou ele já é o preço da tabela (nada a aplicar). */
export function impactOf(view: SuggestionLike): SuggestionImpact | null {
  const to = view.suggestedPrice
  if (to == null || to <= 0) return null
  const from = view.currentPrice ?? null
  if (from === to) return null
  const marginFrom = view.currentMarginPct ?? null
  const marginTo = view.suggestedMarginPct ?? null
  return {
    from, to, priceDelta: from == null ? null : round(to - from, 2), marginFrom, marginTo,
    marginDelta: marginFrom == null || marginTo == null ? null : round(marginTo - marginFrom, 2),
  }
}

/** Tom do chip da margem (CA 4): crítico abaixo do mínimo, alerta abaixo do sugerido. */
export function toneOf(view: SuggestionLike): StatusTone {
  switch (view.marginTone) {
    case 'Crit': return 'crit'
    case 'Warn': return 'warn'
    case 'Ok': return 'ok'
    default: return 'neutral'
  }
}

/** "+2,5 p.p." / "−1 p.p.": a diferença da margem com sinal. */
export function formatPoints(value: number): string {
  const sign = value > 0 ? '+' : value < 0 ? '−' : ''
  return `${sign}${Math.abs(value).toLocaleString('pt-BR', { maximumFractionDigits: 2 })} p.p.`
}

/** Dicas da formação de preço (CAT-08 CA 9). */
export const SUGGESTION_DICAS = {
  referencia: 'Custo de uma unidade pela ficha de custo do item (material, mão de obra e demais custos). Sem ficha gravada, a revenda entra pelo próprio custo do item.',
  minimo: 'O menor preço que ainda dá a margem mínima da política (ou o mínimo fixo da ficha). Sem margem mínima, não há mínimo.',
  margem: 'Quanto sobra do preço da tabela depois do custo de referência e das despesas "por dentro" (impostos, comissão e despesas), em % do preço.',
}
