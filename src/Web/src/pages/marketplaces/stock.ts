import { CircleAlert, CircleCheck, CircleOff, Clock, Eye, Hourglass, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'

/**
 * Textos do estoque publicado (MKT-00g1). Diz-se **Estoque publicado**, **Reserva de segurança**, **Conta do canal**, **Anúncio** e **Vínculo**; as chaves são
 * "Importar pedidos", "Enviar estoque" e "Enviar preço". Nunca "estoque do canal", "quota", "buffer" nem "sincronização".
 */
export const STOCK = {
  block: 'O que o canal enxerga',
  wouldPublish: 'Seria publicado: ainda não enviado ao canal',
  notSentYet: 'Ainda não enviado ao canal',
  empty: 'Vincule o anúncio para publicar o estoque',
  emptyAction: 'Vincular',
  error: 'Não foi possível carregar o estoque publicado',
  retry: 'Tentar de novo',
  nextAfterSafety: 'Conferir o estoque publicado',
  nextAfterTurnOn: 'Ver o envio',
  publishStock: 'Enviar estoque',
  publishPrice: 'Enviar preço',
  priceLater: 'Chega com o preço publicado',
  safety: 'Reserva de segurança',
  published: 'Estoque publicado',
  location: 'Local de estoque',
  overrides: 'Reserva por produto',
  otherSystem: 'Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui.',
  otherSystemRisk: 'Se dois sistemas mudam o mesmo número no canal, eles brigam entre si: um sobrescreve o outro e o anúncio pode mostrar estoque que você não tem. Confirme antes, se puder.',
  understood: 'Entendi',
  alsoTurnsOffStock: "Isto também desliga 'Enviar estoque'",
  turnOn: 'Ligar e enviar',
  apply: 'Aplicar e reenviar',
  refresh: 'Atualizar',
  awaitingApproval: 'Aguardando aprovação',
  approve: 'Aprovar e ligar',
  zeroOne: 'Zerar este anúncio no canal',
  requestedBy: 'Quem pediu escolheu',
} as const

/** O que cada chave faz, na ordem da tela (CA 8). */
export const SWITCH_LINES = {
  importOrders: 'Traz os pedidos pagos no canal para cá e segura o estoque. Nada é enviado ao canal.',
  publishStock: 'Manda ao canal o estoque publicado de cada anúncio vinculado: o disponível do local menos a reserva de segurança.',
  publishPrice: 'Manda ao canal o preço da tabela da conta, nunca abaixo do mínimo.',
} as const

export const STOCK_DICAS = {
  publicado: 'O número que o sistema mostra ao canal em cada anúncio: o disponível do local da conta menos a reserva de segurança, dividido pela quantidade por unidade vendida e arredondado para baixo. Nunca fica negativo.',
  reserva: 'A folga que nunca é publicada, em unidades. Com reserva 2, um produto com 10 disponíveis aparece com 8 no canal. A reserva por produto vence a da conta.',
  importar: 'Ligada, cada pedido pago no canal vira um pedido de venda aqui e segura o estoque. "Enviar estoque" só liga com ela ligada.',
  enviarEstoque: 'Ligada, o sistema passa a mandar ao canal o estoque publicado de cada anúncio vinculado. Antes de ligar, a prévia mostra anúncio por anúncio o que muda.',
  enviarPreco: 'Ligada, o preço do anúncio passa a vir da tabela de preço da conta. Chega numa próxima etapa.',
} as const

/** Respostas da pergunta do outro sistema (CA 15). */
export const OTHER_SYSTEM_OPTIONS = [
  { value: 'No', label: 'Não' },
  { value: 'YesDisabled', label: 'Sim, já desliguei' },
  { value: 'Unknown', label: 'Não sei' },
] as const

/** Grupos da prévia, na ordem da tela. */
export const GROUPS = ['ToZero', 'DropHalf', 'Drop', 'Rise', 'Same', 'Unread', 'Excluded'] as const
export type GroupKey = (typeof GROUPS)[number]

export const GROUP_TITLES: Record<GroupKey, string> = {
  ToZero: 'Vão a zero',
  DropHalf: 'Caem mais da metade',
  Drop: 'Caem menos da metade',
  Rise: 'Sobem',
  Same: 'Ficam iguais',
  Unread: 'Não lido',
  Excluded: 'Não entram',
}

interface GroupCount { key: string; count: number }

const n = (v: number) => new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 }).format(v)

/** Os totais no topo da prévia (CA 12): "37 vão a zero · 12 caem mais da metade · 45 sobem · 210 ficam iguais"; "caem menos da metade" e "não lido" só quando há. */
export function previewTotals(groups: readonly GroupCount[]): string {
  const count = (key: string) => groups.find((g) => g.key === key)?.count ?? 0
  const parts = [`${count('ToZero')} vão a zero`, `${count('DropHalf')} caem mais da metade`]
  if (count('Drop') > 0) parts.push(`${count('Drop')} caem menos da metade`)
  parts.push(`${count('Rise')} sobem`, `${count('Same')} ficam iguais`)
  if (count('Unread') > 0) parts.push(`${count('Unread')} não lidos`)
  return parts.join(' · ')
}

/** "Quantidades do canal lidas hoje às 14h10" (CA 14), no fuso de São Paulo. */
export function readAtPhrase(readAt: string | null | undefined, now: Date = new Date()): string {
  if (!readAt) return 'Quantidades do canal ainda não lidas'
  const at = new Date(readAt)
  const zone = { timeZone: 'America/Sao_Paulo' } as const
  const day = (d: Date) => d.toLocaleDateString('pt-BR', zone)
  const hh = at.toLocaleTimeString('pt-BR', { ...zone, hour: '2-digit', minute: '2-digit' }).replace(':', 'h')
  return day(at) === day(now) ? `Quantidades do canal lidas hoje às ${hh}` : `Quantidades do canal lidas em ${day(at)} às ${hh}`
}

export interface StockLine {
  state: string
  reason?: string | null
  isKit: boolean
  onHand?: number | null
  reserved?: number | null
  available?: number | null
  safety: number
  unitsPerSale: number
  target?: number | null
  limitingCode?: string | null
  limitingName?: string | null
  limitingAvailable?: number | null
}

/**
 * A conta feita (CA 20): "Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal". Com quantidade por unidade maior que 1, "÷ 6 por
 * venda"; para o kit, os kits inteiros e o componente que limita.
 */
export function stockFormula(line: StockLine): string {
  if (line.target === null || line.target === undefined) return ''
  // Sem permissão de ver o estoque, o servidor manda só o alvo (revisão, achado 7).
  if (line.available === null || line.available === undefined) return `${n(line.target)} no canal`
  const start = line.isKit
    ? `Kits inteiros pelo menor componente: disponível ${n(line.available)}`
    : `Físico ${n(line.onHand ?? 0)} − reservado ${n(line.reserved ?? 0)} = disponível ${n(line.available)}`
  const per = line.unitsPerSale > 1 ? ` ÷ ${n(line.unitsPerSale)} por venda` : ''
  return `${start} · − ${STOCK.safety.toLowerCase()} ${n(line.safety)}${per} = ${n(line.target)} no canal`
}

/** "Limitado por: PAR-01 Parafuso M6, 14 disponíveis" (kit). */
export function limitingPhrase(line: StockLine): string | null {
  if (!line.isKit || !line.limitingName) return null
  return `Limitado por: ${line.limitingCode ? line.limitingCode + ' ' : ''}${line.limitingName}, ${n(line.limitingAvailable ?? 0)} disponíveis`
}

/** A coluna Estoque da lista: "8 no canal · 10 disponíveis". */
export function stockColumn(line: StockLine | null | undefined): string {
  if (!line || line.state === 'Unlinked' || line.target === null || line.target === undefined) return '—'
  if (line.available === null || line.available === undefined) return `${n(line.target)} no canal`
  return `${n(line.target)} no canal · ${n(line.available)} disponíveis`
}

interface Look { tone: StatusTone; label: string; Icon: LucideIcon }

/** Situação do estoque publicado, sempre com ícone e texto (nunca só cor). */
export function stockLook(state: string): Look {
  switch (state) {
    case 'Pending': return { tone: 'info', label: 'Aguardando envio', Icon: Clock }
    case 'AwaitingApproval': return { tone: 'warn', label: STOCK.awaitingApproval, Icon: Hourglass }
    case 'Off': return { tone: 'neutral', label: 'Fora do envio de estoque', Icon: CircleOff }
    case 'InSync': return { tone: 'ok', label: 'Em dia', Icon: CircleCheck }
    case 'Unlinked': return { tone: 'neutral', label: 'Sem vínculo', Icon: CircleAlert }
    default: return { tone: 'info', label: 'Seria publicado', Icon: Eye }
  }
}

/** Reserva de segurança digitada: inteiro, 0 ou mais (U-12). Nulo = válida. */
export function safetyError(text: string): string | null {
  const t = text.trim()
  if (t === '') return 'Informe a reserva em unidades, 0 ou mais.'
  if (!/^\d{1,7}$/.test(t)) return 'Use um número inteiro de unidades, 0 ou mais.'
  return null
}
