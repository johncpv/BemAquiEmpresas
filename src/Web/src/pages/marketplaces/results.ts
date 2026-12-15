import type { StatusTone } from '@/components/ui/status-chip'
import { formatMoney } from '@/lib/format'

/**
 * Textos e regras de tela do Resultado do canal (MKT-00n). Diz-se "Resultado do canal", "Previsto", "Realizado", "sobrou";
 * nunca "DRE do canal" nem "lucro" (revisão §6). Os números vêm prontos do servidor: aqui só se escolhe o que mostrar.
 */
export const RESULT_TITLE = 'Resultado do canal'
export const PREVIEW = 'Previsto'
export const FINAL = 'Realizado'
export const BOTH = 'Os dois'
export const RESULT_EMPTY = 'Ainda não há pedidos no período. Depois do primeiro pedido, o resultado aparece aqui.'
export const RESULT_ERROR = 'Não foi possível calcular o resultado.'
export const RETRY = 'Tentar de novo'
export const NO_COST_PERMISSION = 'Os valores de resultado exigem permissão de custo e margem'
export const NO_FINANCE = 'O repasse exige o Financeiro'
export const ESTIMATED_TAX = 'Imposto estimado'
export const MISSING_TAX = 'Sem imposto: falta a nota'
export const BEFORE_TAX = 'Antes do imposto'
export const INFORM_TAX = 'Informar o imposto estimado'
export const PAYOUT_PENDING = 'Repasse ainda não conferido'
export const PAYOUT_PENDING_TEXT = 'Usando as tarifas esperadas. Será ajustado quando o repasse chegar.'
export const SEE_PAYOUTS = 'Ver repasses'
export const NO_COST = 'Sem custo'
export const SEE_PRODUCT = 'Ver o produto'
export const SEE_RESULT = 'Ver o resultado'
export const NO_SALES_MONTH = 'Ainda não há vendas neste mês'
export const FORMULA = 'receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto = sobrou'
export const HOW_MUCH_LEFT = 'Quanto sobrou'
export const SEE_AS_TABLE = 'Ver como tabela'
export const TAX_PARAM = 'Imposto estimado sobre a venda (%)'
export const SOON = 'Chega numa próxima etapa'
export const FEES_TO_CONFIRM = 'Tarifas a confirmar'
/** Revisão B6: o estimado é calculado na leitura; mudar o percentual muda o passado sem nota. */
export const HISTORY_NOTE = 'Mudar o percentual muda também o imposto estimado dos pedidos já feitos que ainda não têm nota.'

export const RESULT_DICAS = {
  previstoRealizado: 'Previsto usa as tarifas que o canal informou no pedido. Realizado usa as tarifas finais do repasse importado. Quando os dois existem, a tela mostra os dois lado a lado.',
  impostoEstimado: 'Enquanto o pedido não tem nota emitida pelo sistema, o imposto é a receita do pedido (já sem as devoluções) vezes o percentual informado na conta do canal. Mudar o percentual muda também o imposto estimado dos pedidos já feitos que ainda não têm nota.',
  semImposto: 'O pedido não tem nota emitida pelo sistema e a conta do canal não tem o percentual de imposto estimado. O imposto fica fora da conta, e a sobra é antes do imposto.',
  tarifasAConfirmar: 'O canal ainda não informou as tarifas deste pedido. Ele fica fora da sobra até as tarifas chegarem; tarifa não informada não vale zero.',
  repasse: 'O pedido foi entregue, mas o repasse do canal ainda não foi importado. A conta usa as tarifas esperadas e será ajustada quando o repasse chegar.',
  rateio: 'Na visão por produto, as tarifas do pedido são divididas entre os itens pelo valor de cada linha; o resto de centavos fica na maior linha. A soma dos produtos é igual à dos pedidos.',
} as const

export type ResultMode = 'Expected' | 'Final' | 'Both'

export const MODES: { value: ResultMode; label: string }[] = [
  { value: 'Expected', label: PREVIEW },
  { value: 'Final', label: FINAL },
  { value: 'Both', label: BOTH },
]

/** Padrão do seletor (CA 10): "Os dois" no computador; no celular (400 px), realizado quando houver e previsto quando não. */
export function defaultMode(mobile: boolean, hasFinal: boolean): ResultMode {
  if (!mobile) return 'Both'
  return hasFinal ? 'Final' : 'Expected'
}

/** Percentual com 1 casa (o servidor já arredondou); "—" quando não há (receita zero ou sem custo). */
export function formatPercent(value: number | null | undefined): string {
  if (value == null) return '—'
  return `${value.toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}%`
}

export function money(value: number | null | undefined): string {
  return value == null ? '—' : formatMoney(value)
}

/** "Este mês no {canal}: vendeu R$ X, sobrou R$ Y (Z%)"; sem custo e margem: "Este mês no {canal}: vendeu R$ X" (CA 14 e 19). */
export function monthPhrase(channel: string, revenue: number, leftover: number | null | undefined, percent: number | null | undefined, canSeeCost: boolean): string {
  const sold = `Este mês no ${channel}: vendeu ${formatMoney(revenue)}`
  if (!canSeeCost || leftover == null) return sold
  return `${sold}, sobrou ${formatMoney(leftover)} (${formatPercent(percent)})`
}

/** "62% já confirmado pelo repasse". */
export function confirmedPhrase(percent: number | null | undefined): string | null {
  return percent == null ? null : `${percent.toLocaleString('pt-BR')}% já confirmado pelo repasse`
}

/** "dos quais R$ X sem custo, fora da conta" e "R$ Y com tarifas a confirmar, fora da conta" (revisão M1 e M2). */
export function outsidePhrase(noCostRevenue: number | null | undefined, feesToConfirmRevenue: number | null | undefined): string | null {
  const parts: string[] = []
  if (noCostRevenue) parts.push(`${formatMoney(noCostRevenue)} sem custo`)
  if (feesToConfirmRevenue) parts.push(`${formatMoney(feesToConfirmRevenue)} com tarifas a confirmar`)
  return parts.length === 0 ? null : `dos quais ${parts.join(' e ')}, fora da conta`
}

/** "N pedidos com tarifas a confirmar". */
export function feesToConfirmPhrase(count: number | null | undefined): string | null {
  if (!count) return null
  return count === 1 ? '1 pedido com tarifas a confirmar, fora da sobra' : `${count.toLocaleString('pt-BR')} pedidos com tarifas a confirmar, fora da sobra`
}

/** "N pedidos sem custo fora da conta". */
export function noCostPhrase(count: number): string | null {
  if (count <= 0) return null
  return count === 1 ? '1 pedido sem custo fora da conta' : `${count.toLocaleString('pt-BR')} pedidos sem custo fora da conta`
}

/** Chip do imposto: da nota, nota enviada pelo lojista, estimado (com chip) ou "Sem imposto: falta a nota". */
export function taxLook(state: string | null | undefined): { tone: StatusTone; label: string } | null {
  switch (state) {
    case 'Estimated': return { tone: 'info', label: ESTIMATED_TAX }
    case 'Missing': return { tone: 'warn', label: MISSING_TAX }
    case 'ExternalXml': return { tone: 'neutral', label: 'Nota enviada pelo lojista' }
    case 'Invoice': return { tone: 'ok', label: 'Da nota' }
    default: return null
  }
}

/** "Percentual informado em {data} por {pessoa}". */
export function estimatedTaxHint(at: string | null | undefined, by: string | null | undefined): string {
  if (!at) return RESULT_DICAS.impostoEstimado
  const date = new Date(at).toLocaleDateString('pt-BR', { timeZone: 'America/Sao_Paulo' })
  return `Percentual informado em ${date} por ${by ?? 'alguém da empresa'}. ${HISTORY_NOTE}`
}

/** Comparação com o período anterior em texto (CA 15). */
export function previousPhrase(current: number | null | undefined, previous: number | null | undefined): string | null {
  if (current == null || previous == null) return null
  if (previous === 0) return current === 0 ? 'Igual ao período anterior' : `Período anterior: ${formatMoney(previous)}`
  const diff = Math.round(((current - previous) / Math.abs(previous)) * 1000) / 10
  if (diff === 0) return 'Igual ao período anterior'
  const pct = Math.abs(diff).toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })
  return diff > 0 ? `${pct}% acima do período anterior (${formatMoney(previous)})` : `${pct}% abaixo do período anterior (${formatMoney(previous)})`
}

/** Atalhos do período: este mês, mês passado e últimos 30 dias, em datas de negócio (America/Sao_Paulo). */
export function periodShortcut(kind: 'month' | 'previous' | 'last30', today: Date = new Date()): { from: string; to: string } {
  const local = new Date(today.toLocaleString('en-US', { timeZone: 'America/Sao_Paulo' }))
  const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
  if (kind === 'month') return { from: iso(new Date(local.getFullYear(), local.getMonth(), 1)), to: iso(local) }
  if (kind === 'previous') return { from: iso(new Date(local.getFullYear(), local.getMonth() - 1, 1)), to: iso(new Date(local.getFullYear(), local.getMonth(), 0)) }
  const start = new Date(local)
  start.setDate(start.getDate() - 29)
  return { from: iso(start), to: iso(local) }
}

export type ResultSearch = { de?: string; ate?: string; conta?: string; visao?: string; so?: string; pagina?: number }

export const VIEWS = [
  { value: 'contas', label: 'Por conta' },
  { value: 'produtos', label: 'Por produto' },
  { value: 'pedidos', label: 'Por pedido' },
] as const

/** O alerta abre a visão filtrada (CA 21). */
export function alertTarget(view: string): Pick<ResultSearch, 'visao' | 'so'> {
  switch (view) {
    case 'products-low': return { visao: 'produtos', so: 'low' }
    case 'orders-below-minimum': return { visao: 'pedidos', so: 'below-minimum' }
    case 'orders-no-cost': return { visao: 'pedidos', so: 'no-cost' }
    default: return { visao: 'contas', so: undefined }
  }
}

/** "6,5" ou "6.5" → 6.5; vazio → null; texto que não é número → NaN (o formulário recusa antes de enviar). */
export function parsePercent(text: string): number | null {
  const t = text.trim().replace('%', '').replace(',', '.')
  if (t === '') return null
  return /^\d{1,3}(\.\d{1,2})?$/.test(t) ? Number(t) : Number.NaN
}
