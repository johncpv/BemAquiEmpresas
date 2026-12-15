import type { StatusTone } from '@/components/ui/status-chip'

/** Textos das pendências dos pedidos do canal (MKT-00j2). Os nomes das pendências são os do plano (telas §0); nunca o código do canal. */
export const PENDINGS_TITLE = 'Pendências'
export const PENDINGS_DESCRIPTION = 'O que cada pedido do canal precisa de você, com o prazo de despacho e a saída ao lado.'
export const EMPTY_PENDINGS = 'Nenhuma pendência. Tudo certo com os pedidos do canal.'
export const EMPTY_PENDINGS_ACTION = 'Ver pedidos do canal'
export const PENDINGS_ERROR = 'Não foi possível carregar as pendências'
export const RETRY = 'Tentar de novo'
export const RESOLVED = 'Pendência resolvida'
export const AWAITING_CHANNEL = 'Aguardando o canal confirmar'
export const AWAITING_LINK = 'Aguardando vínculo'
export const SOLD_WITHOUT_STOCK = 'Vendido sem saldo'
export const SOLD_BELOW_MINIMUM = 'Vendido abaixo do mínimo'
export const CHANNEL_FULFILLMENT = 'Enviado pelo canal'
export const CHANNEL_FULFILLMENT_EFFECT = 'Enviado pelo canal: não baixa o seu estoque'
export const GENERIC_LINE = 'Linha com produto genérico'
export const GENERIC_CONFIRM = 'O pedido entra agora com o produto genérico. O estoque do produto real não será baixado e a nota fiscal do pedido só poderá ser emitida depois de trocar o produto genérico pelo real.'
export const MIXED_FULFILLMENT = 'Carrinho com envio misto'
/** Revisão B3: a fila mostra até 1000 pendências; o resto pede filtro. */
export function moreText(more: number): string {
  return `e mais ${more} ${more === 1 ? 'pendência' : 'pendências'}: filtre por conta, canal ou tipo`
}
export const BUYER_DIFFERS = 'O canal informou um endereço diferente do cadastro'
export const PROTECTED = 'Dado protegido'
export const VIEW_ORDER = 'Ver o pedido'

/** As saídas por código (o servidor diz quais valem para cada pendência). "… no {canal} (abre em outra aba)" leva o nome do canal. */
export function actionLabel(action: string, channelName: string): string {
  switch (action) {
    case 'link': return 'Vincular agora'
    case 'use_generic': return 'Usar produto genérico'
    case 'adjust_stock': return 'Ajustar estoque'
    case 'buy': return 'Comprar'
    case 'reserve_other': return 'Reservar de outro local'
    case 'cancel_in_channel': return `Cancelar no ${channelName} (abre em outra aba)`
    case 'send_invoice_in_channel': return `Enviar a nota no ${channelName} (abre em outra aba)`
    case 'done': return 'Já fiz'
    case 'mark_seen': return 'Marcar como visto'
    case 'price_table': return 'Ver tabela de preço'
    case 'complete_buyer': return 'Completar o cadastro do comprador'
    case 'retry': return RETRY
    case 'view_order': return VIEW_ORDER
    case 'new_sales_order': return 'Lançar pedido de venda'
    case 'view_incidents': return 'Ver ocorrências'
    case 'resend_invoice': return 'Reenviar nota'
    case 'send_external_invoice': return 'Enviar o XML da nota'
    default: return action
  }
}

export const PENDING_DICAS = {
  aguardando: 'O pedido chegou do canal com um anúncio sem vínculo com produto. Ele ainda não é pedido de venda; as linhas vinculadas já seguram o estoque. Vincule o anúncio para o pedido entrar.',
  semSaldo: 'O pedido entrou mesmo faltando peça, porque já foi vendido no canal. O que havia ficou reservado; entrando saldo, a reserva se completa sozinha.',
  abaixo: 'A venda entrou com o preço abaixo do mínimo da sua política. Nada é bloqueado: revise o preço do anúncio e marque como visto.',
  generico: 'Produto do tipo serviço, sem estoque, escolhido pela empresa para receber a linha de anúncio sem vínculo. Só entra com o seu clique e confirmação; o estoque do produto real não baixa e a nota fica bloqueada até a troca.',
  misto: 'Parte do carrinho sai do centro de distribuição do canal e parte do seu estoque. O sistema não escolhe por você: lance o pedido de venda só com o que sai do seu estoque.',
} as const

/** Tom do chip da pendência: crítico (sem saldo, prazo perto) em vermelho; o que só informa, azul; o resto, âmbar. */
export function pendingTone(kind: string, critical: boolean): StatusTone {
  if (critical) return 'crit'
  if (kind === 'SoldBelowMinimum') return 'info'
  return 'warn'
}

const SP = 'America/Sao_Paulo'

/** "Despachar até 05/12 às 14h" no horário de Brasília (o minuto só quando não é hora cheia). */
export function shipByText(iso: string): string {
  const date = new Date(iso)
  const parts = new Intl.DateTimeFormat('pt-BR', { timeZone: SP, day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(date)
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? ''
  const hour = String(Number(get('hour')))
  const minute = get('minute')
  return `Despachar até ${get('day')}/${get('month')} às ${hour}h${minute === '00' ? '' : minute}`
}

/** Link do ajuste do Estoque com produto, local e quantidade preenchidos ("Ajustar estoque", CA 11). */
export function adjustStockSearch(itemId: string, locationId: string | null | undefined, quantity: number): Record<string, string> {
  return { item: itemId, ...(locationId ? { local: locationId } : {}), quantidade: String(quantity) }
}

export const PAGE_SIZE = 20
