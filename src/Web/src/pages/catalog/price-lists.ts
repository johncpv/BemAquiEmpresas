/**
 * Tabelas de preço no front (CAT-03a): rótulos de tipo, canal, regra, vigência e situação. Quem calcula o preço e decide a ordem é o servidor
 * (o resolvedor do Catálogo); aqui só se descreve o que ele vai fazer.
 */

export const PRICE_LISTS = '/app/catalogo/tabelas-de-preco'

export const CHANNEL_LABELS: Record<string, string> = {
  Pos: 'PDV', Online: 'Loja virtual', Delivery: 'Delivery', DirectSale: 'Venda direta', Marketplace: 'Marketplace', ConnectedApp: 'Aplicativo conectado',
}

/** Canais que a tela oferece sempre. */
export const CHANNEL_CHOICES = ['DirectSale', 'Pos', 'Online', 'Delivery', 'ConnectedApp'] as const

/** Canais do formulário (MKT-00h): "Marketplace" só com o módulo de canais de venda liberado (ou na tabela que já é do canal). */
export function channelChoices(marketplaceAvailable: boolean | undefined, current?: string): string[] {
  const choices: string[] = [...CHANNEL_CHOICES]
  if (marketplaceAvailable || current === 'Marketplace') choices.push('Marketplace')
  return choices
}

export const KIND_LABELS: Record<string, string> = { Default: 'Padrão', Channel: 'Canal', Customer: 'Cliente', Promotion: 'Promoção' }

export const ROUNDING_LABELS: Record<string, string> = {
  Cent: 'No centavo', Up010: 'Para cima em R$ 0,10', Up050: 'Para cima em R$ 0,50', Up100: 'Para cima em R$ 1,00', End90: 'Terminar em ,90', End99: 'Terminar em ,99',
}

export const ORIGIN_LABELS: Record<string, string> = { Default: 'tabela padrão', Channel: 'tabela do canal', Customer: 'tabela do cliente', Promotion: 'promoção' }

export const PRICE_LIST_DICAS = {
  ordem: 'Para cada produto vale, nesta ordem: a promoção vigente do canal (ou de todos; entre promoções, o menor preço), a tabela do cliente, a tabela do canal (do aplicativo antes da geral) e a padrão. Produto sem preço numa tabela cai para a próxima.',
  derivada: 'Tabela derivada acompanha outra sozinha: "Balcão − 8%" muda quando o preço da Balcão muda. A tabela pelo custo só muda quando alguém clica em "Gerar preços pelo custo".',
  excecao: 'Preço fixo de um produto numa tabela derivada ou pelo custo. Ele vence a regra até você clicar em "Voltar à regra".',
}

export interface PriceListLike {
  kind: string
  channel: string
  allChannels: boolean
  appName?: string | null
  ruleKind: string
  baseListName?: string | null
  adjustPct?: number | null
  adjustAmount?: number | null
  marginPct?: number | null
  validFrom?: string | null
  validTo?: string | null
  isActive: boolean
  isDefault: boolean
  inForce: boolean
  customerCount: number
}

const num = (value: number, digits = 2) => value.toLocaleString('pt-BR', { minimumFractionDigits: digits, maximumFractionDigits: 4 })
const money = (value: number) => value.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' }).replace(/\s/g, ' ')
const date = (iso: string) => `${iso.slice(8, 10)}/${iso.slice(5, 7)}/${iso.slice(0, 4)}`

/** A regra em uma linha: "Preço próprio", "Balcão − 8,00%", "Balcão + R$ 5,00" ou "Custo de referência com margem de 40,00%". */
export function ruleLabel(l: PriceListLike): string {
  if (l.ruleKind === 'BaseList') {
    const base = l.baseListName ?? 'base'
    if (l.adjustPct != null) return `${base} ${l.adjustPct < 0 ? '−' : '+'} ${num(Math.abs(l.adjustPct))}%`
    if (l.adjustAmount != null) return `${base} ${l.adjustAmount < 0 ? '−' : '+'} ${money(Math.abs(l.adjustAmount))}`
    return base
  }

  if (l.ruleKind === 'ReferenceCost') return `Custo de referência com margem de ${num(l.marginPct ?? 0)}%`
  return 'Preço próprio por produto'
}

/** Para quem vale: "Todos (padrão)", "Venda direta", "Aplicativo conectado: Conecta", "Todos os canais", "3 clientes". */
export function scopeLabel(l: PriceListLike): string {
  if (l.isDefault) return 'Todos os canais e clientes (padrão)'
  if (l.kind === 'Customer') return l.customerCount === 1 ? '1 cliente' : `${String(l.customerCount)} clientes`
  if (l.kind === 'Promotion' && l.allChannels) return 'Todos os canais'
  const channel = CHANNEL_LABELS[l.channel] ?? l.channel
  return l.channel === 'ConnectedApp' ? `${channel}: ${l.appName ?? 'todos os aplicativos'}` : channel
}

/** Vigência: "Sempre", "De 01/12/2026 a 31/12/2026", "A partir de 01/12/2026" ou "Até 31/12/2026". */
export function validityLabel(from?: string | null, to?: string | null): string {
  if (from && to) return `De ${date(from)} a ${date(to)}`
  if (from) return `A partir de ${date(from)}`
  if (to) return `Até ${date(to)}`
  return 'Sempre'
}

/** Situação com a vigência de hoje (data de negócio aaaa-mm-dd): inativa, agendada, encerrada ou vigente. */
export function statusOf(l: PriceListLike, today: string): { tone: 'ok' | 'info' | 'neutral'; label: string } {
  if (!l.isActive) return { tone: 'neutral', label: 'Inativa' }
  if (l.inForce) return { tone: 'ok', label: l.isDefault ? 'Padrão' : 'Vigente' }
  if (l.validFrom && l.validFrom > today) return { tone: 'info', label: 'Agendada' }
  return { tone: 'neutral', label: 'Encerrada' }
}

/** Data de negócio de hoje (aaaa-mm-dd) em America/Sao_Paulo. */
export const businessToday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
