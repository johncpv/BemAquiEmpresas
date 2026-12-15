import { formatMoney } from '@/lib/format'
import type { StatusTone } from '@/components/ui/status-chip'

/** Situação do pedido (VND-02a) com o rótulo e o tom do chip (texto sempre junto da cor). */
export const ORDER_STATUS: Record<string, { label: string; tone: StatusTone }> = {
  Draft: { label: 'Rascunho', tone: 'info' },
  Open: { label: 'Aberto', tone: 'warn' },
  AwaitingPayment: { label: 'Aguardando pagamento', tone: 'warn' },
  Paid: { label: 'Pago', tone: 'ok' },
  Cancelled: { label: 'Cancelado', tone: 'neutral' },
  Picked: { label: 'Separado', tone: 'info' },
  Shipped: { label: 'Enviado', tone: 'info' },
  Delivered: { label: 'Entregue', tone: 'ok' },
  Invoiced: { label: 'Faturado', tone: 'ok' },
}

export function statusChip(status: string): { label: string; tone: StatusTone } {
  return ORDER_STATUS[status] ?? { label: status, tone: 'neutral' }
}

/** Grupos da lista pelo próximo passo, na ordem da tela (VND-02b-1: separar, enviar e confirmar a entrega; VND-02b-2: "Para emitir nota"). */
export const NEXT_STEPS = [
  { step: 'Confirm', label: 'Para confirmar', action: 'Confirmar pedido' },
  { step: 'Charge', label: 'Para cobrar', action: 'Gerar cobrança' },
  { step: 'AwaitPayment', label: 'Aguardando pagamento', action: 'Registrar pagamento' },
  { step: 'Pick', label: 'Para separar', action: 'Separar' },
  { step: 'IssueInvoice', label: 'Para emitir nota', action: 'Emitir nota' },
  { step: 'Ship', label: 'Para enviar', action: 'Informar envio' },
  { step: 'ConfirmDelivery', label: 'Enviados', action: 'Confirmar entrega' },
] as const

export type NextStep = (typeof NEXT_STEPS)[number]['step']

export function isNextStep(value: unknown): value is NextStep {
  return NEXT_STEPS.some((s) => s.step === value)
}

export function nextStepLabel(step: string): string | undefined {
  return NEXT_STEPS.find((s) => s.step === step)?.action
}

export const ORIGIN_LABEL: Record<string, string> = {
  Backoffice: 'Balcão/telefone',
  Conecta: 'Conecta',
  Marketplace: 'Marketplace',
  Api: 'Outro sistema',
  Storefront: 'Loja virtual',
}

/** Faixa de problema com o texto e a ação (tela do pedido). */
export const PROBLEMS: Record<string, { label: string; tone: StatusTone; text: string }> = {
  DiscountNeedsApproval: { label: 'Desconto para aprovar', tone: 'warn', text: 'O desconto passou do limite. Só quem aprova em Vendas pode confirmar este pedido.' },
  ReservationShort: { label: 'Reserva com falta', tone: 'crit', text: 'Parte do estoque reservado não está mais no local. Reponha o item ou ajuste a quantidade.' },
  PaymentInReview: { label: 'Pagamento em conferência', tone: 'warn', text: 'O banco recebeu um valor diferente. O Financeiro confere o pagamento antes de o pedido ficar pago.' },
  BelowMinimum: { label: 'Preço abaixo do mínimo', tone: 'warn', text: 'Há item abaixo do preço mínimo. Peça a aprovação ou, se você aprova em Vendas e não pediu este preço, aprove abaixo.' },
  PaidAfterCancel: { label: 'Pago depois de cancelado', tone: 'crit', text: 'O cliente pagou o boleto depois do cancelamento. Reabra o pedido ou registre a devolução do valor.' },
  PickShortage: { label: 'Falta para separar', tone: 'crit', text: 'Faltou saldo na baixa da venda. O pedido pago tem prioridade na próxima entrada: dê entrada no estoque para separar.' },
}

/** Forma de entrega (VND-02b-1). */
export const SHIPPING_METHOD: Record<string, string> = {
  OwnDelivery: 'Entrega própria',
  Carrier: 'Transportadora',
  Mail: 'Correio',
  CounterPickup: 'Retirada no balcão',
}

/** Formas do "Informar envio" (a retirada vai por "Entregar no balcão"). */
export const SHIP_METHODS = ['OwnDelivery', 'Carrier', 'Mail'] as const

/** Faixa do pedido parado depois do pagamento: âmbar a partir de 2 dias, vermelha a partir de 4. */
export function stalledTone(days: number | null | undefined): 'warn' | 'crit' | null {
  if (days == null || days < 2) return null
  return days >= 4 ? 'crit' : 'warn'
}

/**
 * Próximo passo da tela do pedido depois do pagamento (propositivo): pago → Separar; separado → a nota (aba Nota; sem nota liberada, "Enviar sem nota");
 * faturado → Informar envio; enviado → Confirmar entrega.
 */
export function fulfillmentAction(status: string, invoice?: InvoiceActions | null): { verb: string; dialog: 'pick' | 'ship' | 'deliver' | 'invoice' } | null {
  if (status === 'Paid') return { verb: 'Separar', dialog: 'pick' }
  if (status === 'Picked') {
    if (invoice?.canIssue) return { verb: 'Emitir nota', dialog: 'invoice' }
    if (invoice?.canShipWithoutInvoice) return { verb: 'Enviar sem nota', dialog: 'ship' }
    return null
  }
  if (status === 'Invoiced') return { verb: 'Informar envio', dialog: 'ship' }
  if (status === 'Shipped') return { verb: 'Confirmar entrega', dialog: 'deliver' }
  return null
}

/** O que a aba Nota libera (VND-02b-2), do `invoice` do pedido. */
export interface InvoiceActions {
  canIssue: boolean
  canShipWithoutInvoice: boolean
}

/** Faixa da aba Nota: texto e tom (cor semântica, texto sempre junto). */
export const INVOICE_BANDS: Record<string, { text: string; tone: StatusTone }> = {
  Processing: { text: 'Nota em processamento. Avisaremos quando a SEFAZ responder.', tone: 'info' },
  Rejected: { text: 'Nota rejeitada pela SEFAZ. Veja o motivo e corrija a nota.', tone: 'crit' },
  Denied: { text: 'Nota denegada: a SEFAZ recusou o destinatário. O pedido pode ser cancelado com o estorno da venda.', tone: 'crit' },
  CancelledAfterShipment: { text: 'Nota cancelada depois do envio. Quem cuida do Fiscal decide: nova nota ou devolução.', tone: 'warn' },
  AuthorizedAfterCancel: { text: 'Nota autorizada de pedido cancelado. Cancele a NF-e no Fiscal.', tone: 'crit' },
  TestInvoice: { text: 'Nota de teste (homologação): não vale como nota fiscal. O pedido continua separado; emita a nota em produção.', tone: 'warn' },
}

/** Situação da NF-e da venda em linguagem simples. */
export const INVOICE_STATUS: Record<string, string> = {
  Draft: 'Rascunho',
  Processing: 'Em processamento',
  ContingencyPending: 'Em processamento (SEFAZ demorando)',
  Authorized: 'Autorizada',
  Rejected: 'Rejeitada',
  Denied: 'Denegada',
  Cancelled: 'Cancelada',
}

/** Chave de acesso sem espaços e em maiúsculas (o CNPJ da chave pode ter letras). */
export function cleanAccessKey(value: string): string {
  return value.replace(/\s/g, '').toUpperCase()
}

/** Chave de acesso da NF-e: 44 caracteres, números exceto o CNPJ (posições 7 a 20), que pode ter letras. O servidor confere o resto. */
export function isAccessKey(value: string): boolean {
  return /^\d{6}[0-9A-Z]{14}\d{24}$/.test(cleanAccessKey(value))
}

/** Pago em diante e ainda cancelável (pago ou separado): cancelar estorna a venda e exige quem aprova em Vendas. */
export function cancelsWithRefund(status: string): boolean {
  return status === 'Paid' || status === 'Picked'
}

export const ORDER_DICAS = {
  reservado: 'Reservado é o estoque separado para este pedido: o balcão, a loja virtual e os outros canais já não contam com ele. A reserva sai se o pedido for cancelado ou o prazo de pagamento vencer.',
  separar: 'Separar só registra que os itens do pedido foram reunidos e imprime a lista. Não mexe no estoque: a baixa já aconteceu quando o pedido foi pago e virou venda.',
  rastreio: 'Código que a transportadora ou o correio dá para acompanhar a entrega. Fica só no pedido: não vai nos avisos aos aplicativos conectados.',
  semNota: 'Só com "Enviar sem nota" ligado em Configurações → Parâmetros. O motivo é obrigatório: fica na aba Entrega, na trilha e no relatório de vendas sem nota fiscal. O rascunho da nota é descartado.',
  notaPorFora: 'Use quando a NF-e já foi emitida em outro sistema ou pelo marketplace. O pedido fica faturado e a nota fica registrada, sem passar pelo Emissor.',
  chave: 'Os 44 caracteres da chave de acesso (o CNPJ pode ter letras), impressos no DANFE abaixo do código de barras.',
  conecta: 'O pedido chegou por um aplicativo conectado. Ele não reserva estoque nem gera cobrança sozinho: confira os itens com o cliente e confirme aqui.',
  pagoFora: 'O pedido foi pago fora do sistema (no canal de venda). O preço é o que o comprador pagou lá; o ERP não gera cobrança e não deixa mudar itens, cliente ou preço. A observação e os termos continuam editáveis.',
  pagoDepois: 'O banco avisou o pagamento de um pedido que já estava cancelado. Nada é estornado sozinho: escolha reabrir o pedido (o estoque é reservado de novo) ou registrar que o valor foi devolvido.',
  semSaldo: 'O pedido chegou pago no canal, mas o estoque não cobria tudo. Ele entra assim mesmo (já foi vendido lá), segura o que havia e mostra o que falta para você repor.',
  despacharAte: 'Prazo que o canal de venda deu para a empresa despachar o pedido. Passou dele, o pedido fica com a faixa vermelha "Atrasado"; vence hoje, âmbar.',
  enviadoPeloCanal: 'O canal despacha do centro de distribuição dele: o pedido vira venda e título, mas não reserva nem baixa o seu estoque e não passa pela separação.',
  frete: 'Frete pago pelo comprador no canal. Soma no total do pedido e da venda, à parte dos itens, e não entra na base do desconto.',
  freteAcima: 'O frete veio maior que o valor dos itens. O pedido entrou normalmente; confira no canal se o valor está certo.',
  prazo: 'Sem cobrança, a reserva vale pelo prazo de Configurações → Parâmetros → Pedidos de venda (48 h para pessoa, 2 h para aplicativo). Com boleto, até o dia útil seguinte ao vencimento.',
} as const

/** Rótulo da linha do tempo, em linguagem simples. */
export const TIMELINE_ACTION: Record<string, string> = {
  create: 'Pedido criado',
  edit: 'Pedido alterado',
  confirm: 'Pedido confirmado e estoque reservado',
  charge: 'Cobrança gerada',
  charge_lapsed: 'Cobrança sem pagamento: pedido voltou a aberto',
  pay: 'Pagamento registrado: virou venda',
  cancel: 'Pedido cancelado',
  cancel_paid: 'Pedido cancelado e venda estornada',
  expire: 'Cancelado pelo prazo de pagamento',
  paid_after_cancel: 'Pago depois de cancelado',
  reopen: 'Pedido reaberto: virou venda',
  refund: 'Devolução do valor registrada',
  pick: 'Pedido separado',
  ship: 'Envio informado',
  deliver: 'Entrega confirmada',
  deliver_counter: 'Entregue no balcão',
  invoice: 'Nota autorizada: pedido faturado',
  uninvoice: 'Nota cancelada: pedido voltou a separado',
  price_floor_below: 'Preço abaixo do mínimo gravado',
  price_floor_request: 'Aprovação do preço abaixo do mínimo pedida',
  price_floor_approve: 'Preço abaixo do mínimo aprovado',
  import: 'Pedido recebido de fora (pago no canal ou aguardando o pagamento lá)',
  delivery: 'Entrega atualizada',
}

export function timelineLabel(action: string): string {
  return TIMELINE_ACTION[action] ?? action
}

/** Linha do pedido em edição no formulário. */
export interface DraftLine {
  productId: string
  description: string
  unitCode: string
  price: number
  available: number
  quantity: number
  discount: number
}

/** Totais calculados na tela como prévia (o servidor recalcula e é a fonte). */
export function draftTotals(lines: readonly DraftLine[], orderDiscount = 0) {
  const round = (n: number) => Math.round(n * 100) / 100
  const subtotal = round(lines.reduce((sum, l) => sum + l.price * l.quantity, 0))
  const discounts = round(lines.reduce((sum, l) => sum + l.discount, 0) + orderDiscount)
  return { subtotal, discounts, total: round(subtotal - discounts) }
}

/** Linha que pede mais do que há disponível no local (aviso antes de confirmar). */
export function shortLines(lines: readonly DraftLine[]): DraftLine[] {
  return lines.filter((l) => l.quantity > l.available)
}

/** "Parado" há N dias (filtro da lista). */
export function staleDays(updatedAt: string, now: Date = new Date()): number {
  return Math.floor((now.getTime() - new Date(updatedAt).getTime()) / 86_400_000)
}

/**
 * MKT-00i1: diferença do preço praticado lá fora para a tabela e para o mínimo ("R$ 4,10 abaixo da tabela"). Nulo quando não há com o que comparar.
 * A fonte é a verdade do preço: o texto só informa, nada bloqueia.
 */
export function externalPriceNotes(unitPrice: number, listPrice: number | null | undefined, minimumPrice: number | null | undefined): string[] {
  const notes: string[] = []
  const money = (n: number) => formatMoney(Math.abs(n))
  if (listPrice != null) {
    const diff = Math.round((unitPrice - listPrice) * 100) / 100
    notes.push(diff === 0 ? 'Igual à tabela' : `${money(diff)} ${diff < 0 ? 'abaixo' : 'acima'} da tabela`)
  }

  if (minimumPrice != null && unitPrice < minimumPrice) notes.push(`${money(unitPrice - minimumPrice)} abaixo do mínimo`)
  return notes
}

/** MKT-00i1: o selo do pedido pago fora, com a fonte e o número de fora. */
export function externalBadge(source: string, number?: string | null): string {
  return number ? `${source} · nº ${number}` : source
}

/**
 * MKT-00i1: ação principal da tela do pedido. No pedido pago fora não há cobrança nem "Registrar pagamento" (o pagamento foi lá): aberto, espera; pago, segue a entrega e a nota como os outros (VND-02b-2).
 */
export function externalPrimary<T>(status: string, fulfillment: T | null): T | null {
  return status === 'Open' || status === 'AwaitingPayment' ? null : fulfillment
}

const spDay = (d: Date) => d.toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })

/**
 * MKT-00i2: "Despachar até" com texto (nunca só cor): passou do prazo, "Atrasado" (vermelho); vence hoje em São Paulo, "Vence hoje" (âmbar); senão, no prazo.
 * Pedido já enviado, entregue ou cancelado não tem prazo a cumprir. O pedido enviado pelo canal também não (o estado dele vem do canal, MKT-00k).
 */
export function shipByState(
  shipBy: string | null | undefined, status: string, now: Date = new Date(), withoutStockMovement = false,
): { tone: 'crit' | 'warn' | 'neutral'; label: string } | null {
  if (!shipBy || withoutStockMovement || ['Shipped', 'Delivered', 'Cancelled'].includes(status)) return null
  const due = new Date(shipBy)
  if (due.getTime() < now.getTime()) return { tone: 'crit', label: 'Atrasado' }
  return spDay(due) === spDay(now) ? { tone: 'warn', label: 'Vence hoje' } : { tone: 'neutral', label: 'No prazo' }
}

/** Linha do pedido com o que interessa para a falta (aberto: o que não foi reservado; pago em diante: a falta da baixa da venda). */
export interface ShortageSource {
  description: string
  unitCode: string
  quantity: number | string
  reserved: number | string
  shortage?: number | string | null
}

/** MKT-00i2: as faltas por produto do pedido "Vendido sem saldo". */
export function orderShortages(status: string, lines: readonly ShortageSource[]): { description: string; unitCode: string; missing: number }[] {
  const open = status === 'Open' || status === 'AwaitingPayment'
  const active = open || ['Paid', 'Picked', 'Invoiced'].includes(status)
  if (!active) return []
  return lines
    .map((l) => ({ description: l.description, unitCode: l.unitCode, missing: open ? Number(l.quantity) - Number(l.reserved) : Number(l.shortage ?? 0) }))
    .filter((l) => l.missing > 0)
}

/** MKT-00i2: próximo passo do pedido de canal com falta: "Ver o que falta"; sem falta, o de sempre (ex.: "Separar"). */
export function shortageFirst<T>(shortages: readonly unknown[], fallback: T | null): { verb: string; shortage: true } | T | null {
  return shortages.length > 0 ? { verb: 'Ver o que falta', shortage: true } : fallback
}
