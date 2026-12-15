import { CircleAlert, CircleCheck, CircleX, Clock, History, Layers, Link2, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'

/** Textos da importação de pedidos (MKT-00j1). Diz-se "Pedido do canal", "Importar pedidos" e "Só no espelho"; nunca o código do canal. */
export const ORDERS_TITLE = 'Pedidos do canal'
export const IMPORT_ORDERS = 'Importar pedidos'
export const TURN_ON = 'Ligar a importação de pedidos'
export const TURN_ON_EFFECT = 'A partir de agora, cada pedido pago no canal entra aqui e segura o estoque'
export const EMPTY_ORDERS = "Nenhum pedido do canal ainda. Ligue 'Importar pedidos' para começar."
export const EMPTY_ACTION = 'Ligar a importação'
export const ORDERS_ERROR = 'Não foi possível carregar os pedidos do canal'
export const NEXT_STEP = 'Ver os pedidos do canal'
export const FETCH_ORDER = 'Buscar pedido'
export const RETRY = 'Tentar de novo'
export const PAID_IN_CHANNEL = 'Pago no canal'
export const CANCEL_SALES_ORDER = 'Cancelar o pedido de venda'
export const CANCELLED_IN_CHANNEL = 'CancelledInChannel'
export const AWAITING_LINK_KIND = 'AwaitingLink'

export const ORDER_DICAS = {
  importar: 'Ligada, cada pedido pago no canal vira um pedido de venda aqui e segura o estoque. Os pedidos criados antes de ligar ficam só para consulta, para o estoque não ser baixado duas vezes.',
  espelho: 'O pedido veio do canal, mas ainda não virou pedido de venda. O motivo aparece ao lado (por exemplo, anúncio sem vínculo); resolvido o motivo, use "Tentar de novo".',
} as const

/** Mensagem do alerta crítico de pedido que esgotou as tentativas (a mesma do servidor). */
export function importFailed(number: string): string {
  return `Não foi possível importar o pedido ${number}`
}

interface Look { tone: StatusTone; label: string; Icon: LucideIcon }

/** Situação da importação, sempre com ícone e texto (nunca só cor). "Só no espelho" leva o primeiro motivo. */
export function importLook(state: string, reasons: readonly string[], pendingKinds: readonly string[] = []): Look {
  // Revisão M2: importado e depois cancelado no canal; a pessoa cancela o pedido de venda (o sistema não cancela sozinho).
  if (state === 'Imported' && pendingKinds.includes(CANCELLED_IN_CHANNEL)) return { tone: 'crit', label: 'Importado, cancelado no canal', Icon: CircleAlert }
  // MKT-00j2 CA 7: linha sem vínculo; o pedido de venda ainda não nasceu, mas o pedido não some.
  if (state === 'MirrorOnly' && pendingKinds.includes(AWAITING_LINK_KIND)) return { tone: 'warn', label: 'Aguardando vínculo', Icon: Link2 }
  switch (state) {
    case 'Imported': return { tone: 'ok', label: 'Importado', Icon: CircleCheck }
    case 'MirrorOnly': return { tone: 'warn', label: `Só no espelho: ${reasons[0] ?? 'pendência'}`, Icon: Layers }
    case 'BeforeImport': return { tone: 'neutral', label: 'Anterior à importação', Icon: History }
    // MKT-00k1 CA 2: cancelado no canal antes de virar pedido de venda (só o espelho; a reserva foi liberada).
    case 'Cancelled': return { tone: 'neutral', label: 'Cancelado no canal', Icon: CircleX }
    case 'Failed': return { tone: 'crit', label: 'Não foi possível importar', Icon: CircleAlert }
    default: return { tone: 'info', label: 'Importando', Icon: Clock }
  }
}

const CHANNEL_STATUS: Record<string, string> = {
  PendingPayment: 'Aguardando pagamento',
  Paid: 'Pago',
  ReadyToShip: 'Pronto para enviar',
  Shipped: 'Enviado',
  Delivered: 'Entregue',
  Cancelled: 'Cancelado',
  Returned: 'Devolvido',
}

/** Situação do pedido no canal, em português. */
export function channelStatusLabel(status: string): string {
  return CHANNEL_STATUS[status] ?? status
}

interface ChannelNumbered { externalId: string; channelNumber?: string | null; channelShortName?: string | null; channelName: string }

/** MKT-01e: o número do pedido como o lojista o vê no canal (no carrinho, o número do pacote, sem o tipo da chave). */
export function orderNumber(order: ChannelNumbered): string {
  return order.channelNumber || order.externalId
}

/** MKT-01e CA 23: o selo do pedido ("ML 2000012345678"), quando o canal tem sigla; senão nulo. */
export function channelBadge(order: ChannelNumbered): string | null {
  return order.channelShortName ? `${order.channelShortName} ${orderNumber(order)}` : null
}

/** MKT-01e CA 23: a saída para o pedido no painel do canal, com o nome do canal. */
export function openInChannel(channelName: string): string {
  return `Abrir no ${channelName}`
}

/** Filtros da lista (situação da importação). */
export const IMPORT_FILTERS: { value: string; label: string }[] = [
  { value: '', label: 'Todas as situações' },
  { value: 'Imported', label: 'Importado' },
  { value: 'MirrorOnly', label: 'Só no espelho' },
  { value: 'BeforeImport', label: 'Anterior à importação' },
  { value: 'Cancelled', label: 'Cancelado no canal' },
  { value: 'Failed', label: 'Não foi possível importar' },
]


export const PAGE_SIZE = 20
