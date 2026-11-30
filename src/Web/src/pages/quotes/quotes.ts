import type { CostType, ItemType, PriceRounding, QuoteCostOrigin, QuoteItemKind, QuotePriceSource, QuotePricingMode } from '@/api/generated/model'
import { formatMoney } from '@/lib/format'
import type { Tone } from '../finance/receivables/receivables'

export const QUOTE_STATUS: Record<string, { label: string; tone: Tone }> = {
  Draft: { label: 'Rascunho', tone: 'neutral' },
  Sent: { label: 'Enviado', tone: 'info' },
  Rejected: { label: 'Perdido', tone: 'neutral' },
  Expired: { label: 'Expirado', tone: 'crit' },
  Superseded: { label: 'Substituído', tone: 'neutral' },
  Approved: { label: 'Aprovado', tone: 'ok' },
}

export const ITEM_KINDS = [
  { value: 'Equipment', label: 'Equipamento' },
  { value: 'Product', label: 'Produto' },
  { value: 'Service', label: 'Serviço' },
] as const

/** PRC-00 CA 3: o tipo da linha pelo tipo do item (o servidor aplica a mesma regra). */
export function kindForItemType(type: ItemType): QuoteItemKind {
  if (type === 'Service') return 'Service'
  if (type === 'Finished') return 'Equipment'
  return 'Product'
}

/** Teto da busca de item no servidor (PRC-00 CA 7). */
export const ITEM_SEARCH_LIMIT = 20

/** Linha de apoio do resultado da busca (PRC-00 CA 1 e 2): tipo, unidade e, para quem vê custo, o custo médio. */
export function itemOptionHint(typeLabel: string, unitCode: string, averageCost?: number | null): string {
  const parts = [typeLabel, unitCode]
  if (averageCost != null) parts.push(`custo médio ${formatMoney(averageCost)}`)
  return parts.filter(Boolean).join(' · ')
}

export const COST_SECTIONS: { type: CostType; label: string }[] = [
  { type: 'Material', label: 'Material' },
  { type: 'Labor', label: 'Mão de obra' },
  { type: 'Installation', label: 'Instalação' },
  { type: 'Freight', label: 'Frete' },
  { type: 'Tax', label: 'Impostos estimados' },
  { type: 'Other', label: 'Outros' },
]

export const QUOTE_DICAS = {
  markup: 'Percentual somado ao custo para chegar ao preço. Custo de R$ 1.000,00 com markup de 40% vira R$ 1.400,00.',
  margem: 'Parte do preço que sobra depois do custo. Preço de R$ 1.666,67 com custo de R$ 1.000,00 tem margem de 40%.',
  custoHora: 'Vem do cargo, calculado pelo salário e pelos encargos. Nunca é o custo de um funcionário.',
  custoUnitario: 'Soma da composição para uma unidade do item.',
  digitado: 'Você digitou o preço. Ele não muda quando o custo muda, até voltar ao sugerido.',
  impostos: 'Valor estimado digitado, enquanto o regime tributário não está configurado.',
  despesas: 'Impostos, comissão e despesas variáveis em % do preço, "por dentro": o preço sugerido já os cobre. Na aprovação viram o orçado do projeto (impostos em Impostos, o resto em Outros).',
  tabela: 'Preço da tabela de preços do produto (uma promoção vigente, a do cliente, a de Venda direta ou a padrão, nessa ordem). Ele não muda quando o custo muda; o sugerido aparece ao lado para comparar.',
  sugerido: 'Preço calculado pelo custo, pela margem e pelas despesas da política de preço. Acompanha o custo enquanto ninguém digitar outro preço.',
  origemFicha: 'A composição foi copiada da ficha de custo do item. Mudar aqui não muda a ficha, e mudar a ficha depois não muda este orçamento.',
  padrao: 'Defina o % que a empresa costuma aplicar em Configurações → Parâmetros.',
}

/** "vence em 5 dias", "vence hoje" ou "venceu" (CA 10). */
export function validityLabel(validUntil: string | null | undefined, today: string) {
  if (!validUntil) return ''
  const days = Math.round((Date.parse(validUntil + 'T00:00:00Z') - Date.parse(today + 'T00:00:00Z')) / 86_400_000)
  return days < 0 ? 'venceu' : days === 0 ? 'vence hoje' : days === 1 ? 'vence amanhã' : `vence em ${days} dias`
}

const fmt = (v: number) => v.toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

/** Rótulo do % (CA 12): "Markup 40,00% · Margem 28,57%" ou "Margem 40,00% · Markup 66,67%". */
export function pctLabel(mode: QuotePricingMode, pct: number) {
  if (mode === 'Markup') return `Markup ${fmt(pct)}% · Margem ${fmt(pct <= -100 ? 0 : (pct / (100 + pct)) * 100)}%`
  return pct >= 100 ? `Margem ${fmt(pct)}%` : `Margem ${fmt(pct)}% · Markup ${fmt((pct / (100 - pct)) * 100)}%`
}

/** Arredondamento da política (ADR 0055 §3), como o servidor (`PriceFormation.Round`). */
export function roundPrice(price: number, rounding: PriceRounding = 'Cent') {
  const cents = Math.round(price * 100) / 100
  const up = (step: number) => Math.round(Math.ceil(Math.round(cents / step * 1e6) / 1e6) * step * 100) / 100
  const ending = (end: number) => { const c = Math.floor(cents) + end; return Math.round((c >= cents ? c : c + 1) * 100) / 100 }
  switch (rounding) {
    case 'Up010': return up(0.1)
    case 'Up050': return up(0.5)
    case 'Up100': return up(1)
    case 'End90': return ending(0.9)
    case 'End99': return ending(0.99)
    default: return cents
  }
}

/** Preço sugerido como o servidor calcula (o servidor grava; aqui só para o ao vivo). PRC-03: despesas "por dentro" e arredondamento. */
export function suggested(cost: number, mode: QuotePricingMode, pct: number, variablePct = 0, rounding: PriceRounding = 'Cent') {
  const divisor = mode === 'Margin' ? 1 - (variablePct + pct) / 100 : 1 - variablePct / 100
  if (divisor <= 0) return null
  return roundPrice(mode === 'Margin' ? cost / divisor : (cost * (1 + pct / 100)) / divisor, rounding)
}

/** Margem de contribuição do orçamento em %: (preço − custo − despesas) ÷ preço. */
export const contributionMargin = (price: number, cost: number, expenses: number) => ((price - cost - expenses) / price) * 100

/** Chip de origem do preço (PRC-03 CA 5); nulo = linha sem Precificação (só o "Digitado à mão" de antes). Fora da padrão, o nome da tabela (CAT-03a CA 8). */
export function priceSourceLabel(source: QuotePriceSource | null | undefined, overridden: boolean, listName?: string | null): string | null {
  if (source === 'PriceList') return listName ? `Da tabela ${listName}` : 'Da tabela'
  if (source === 'Suggested') return 'Sugerido'
  return source === 'Manual' || overridden ? 'Digitado à mão' : null
}

const COST_SOURCE_LABELS: Record<string, string> = {
  AverageCost: 'custo médio', LastPurchase: 'última compra', Sheet: 'ficha do componente', HourlyCost: 'custo-hora do cargo', Fixed: 'custo fixado na ficha',
  Value: 'valor da ficha', Manual: 'base manual', None: 'sem custo',
}

/** Origem do custo de uma linha copiada da ficha; nulo = digitada no orçamento. */
export const costSourceLabel = (source: string | null | undefined) => (source ? COST_SOURCE_LABELS[source] ?? null : null)

/** Linha da prévia de "Atualizar custos": mão de obra em horas; material (PRC-03) pelo item e a quantidade. */
export function refreshLineLabel(l: { itemDescription: string; positionName?: string | null; hours: number; costType?: CostType | null; itemName?: string | null }) {
  return l.costType === 'Material' ? `${l.itemDescription} · ${l.itemName ?? 'Material'} · ${l.hours.toLocaleString('pt-BR')} un.` : `${l.itemDescription} · ${l.positionName ?? ''} · ${l.hours} h`
}

/** Origem da composição (PRC-03 CA 2 e 3). */
export function costOriginLabel(origin: QuoteCostOrigin | null | undefined, revision: number | null | undefined) {
  if (origin === 'CostSheet') return `Ficha do item, versão ${revision ?? 1}`
  return origin === 'OwnItem' ? 'Custo do próprio item' : null
}

export const lineTotal = (quantity: number, unitCost: number) => Math.round(quantity * unitCost * 100) / 100
