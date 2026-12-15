import { formatMoney } from '@/lib/format'

/** Textos da nota do pedido do canal (MKT-00p). "Emitir nota", "Emitir todas (N)" e "Aguardando o canal aceitar a nota"; nunca o código do canal. */
export const STAGES = [
  { id: 'ToPick', label: 'A separar', key: 'toPick' },
  { id: 'ToInvoice', label: 'Emitir nota', key: 'toInvoice' },
  { id: 'AwaitingChannel', label: 'Aguardando o canal aceitar a nota', key: 'awaitingChannel' },
  { id: 'ToLabel', label: 'Imprimir etiqueta', key: 'toLabel' },
] as const

export type StageId = (typeof STAGES)[number]['id']

export const ALL_STAGES = 'Todos'
export const STAGE_EMPTY = 'Nada nesta etapa agora.'
export const INVOICE_EMPTY = 'Nada para emitir agora.'
export const STAGES_ERROR = 'Não foi possível carregar as etapas'
export const PREVIEW_ERROR = 'Não foi possível montar a prévia. Tente de novo.'
export const DESKTOP_ONLY = 'Disponível no computador'
export const RESEND = 'Reenviar nota'

/** MKT-01f CA 14: o próximo passo depois de "Nota aceita pelo canal" e o que fazer quando a nota não vai pelo sistema. */
export const NEXT_LABEL = 'Imprimir etiqueta'
export const IN_CHANNEL_HINT = 'Envie a nota no painel do canal e depois marque "Já fiz" na pendência do pedido.'

export const INVOICE_DICAS = {
  aguardando: 'A nota foi autorizada e enviada ao canal. Falta o canal confirmar que aceitou; depois disso o pedido passa a "Imprimir etiqueta".',
  apartir: 'Quando o pedido entra em "Emitir nota": assim que é pago no canal, ou só depois de separado. Vale para os pedidos que ainda não têm nota.',
  intermediador: 'A SEFAZ exige, na nota de pedido de marketplace, o CNPJ do canal (o intermediador) e a identificação da sua conta nele. A identificação vai sozinha; informe só o CNPJ.',
} as const

/** "Emitir todas (12)" ou, com linhas marcadas, "Emitir selecionadas (3)". O número vem sempre da lista ou da seleção. */
export function issueAllLabel(count: number, selected: boolean): string {
  return selected ? `Emitir selecionadas (${count})` : `Emitir todas (${count})`
}

/** O botão final repete o número: "Emitir 1 nota" / "Emitir 12 notas". */
export function issueVerb(count: number): string {
  return count === 1 ? 'Emitir 1 nota' : `Emitir ${count} notas`
}

/** O efeito, dito antes de confirmar (CA 6). */
export function issueEffect(count: number, total: number): string {
  const what = count === 1 ? 'Será emitida 1 nota fiscal de saída' : `Serão emitidas ${count} notas fiscais de saída`
  return `${what}, no valor total de ${formatMoney(total)}. Isso não pode ser desfeito; só pode ser cancelado dentro do prazo da SEFAZ.`
}

/** O resultado anunciado (CA 8): "10 notas emitidas. 2 com problema: ver abaixo." */
export function issueSummary(authorized: number, processing: number, failed: number, stopped: boolean, stopReason?: string | null): string {
  const parts = [authorized === 1 ? '1 nota emitida.' : `${authorized} notas emitidas.`]
  if (processing > 0) parts.push(processing === 1 ? '1 em processamento.' : `${processing} em processamento.`)
  if (failed > 0) parts.push(failed === 1 ? '1 com problema: veja abaixo.' : `${failed} com problema: veja abaixo.`)
  if (stopped) parts.push(`A emissão parou: ${stopReason ?? 'o emissor não respondeu'}.`)
  return parts.join(' ')
}

const OUTCOMES: Record<string, string> = {
  Authorized: 'Emitida',
  Processing: 'Em processamento',
  Rejected: 'Rejeitada',
  Failed: 'Não emitida',
  NotTried: 'Não tentada',
}

export function outcomeLabel(outcome: string): string {
  return OUTCOMES[outcome] ?? outcome
}

const SEND_STATUS: Record<string, { label: string; tone: 'ok' | 'warn' | 'crit' | 'info' | 'neutral' }> = {
  Pending: { label: 'Enviando ao canal', tone: 'info' },
  Sent: { label: 'Aguardando o canal aceitar a nota', tone: 'warn' },
  Accepted: { label: 'Nota aceita pelo canal', tone: 'ok' },
  Failed: { label: 'Nota não entregue ao canal', tone: 'crit' },
  NotRequired: { label: 'Não precisa enviar', tone: 'neutral' },
  Cancelled: { label: 'Nota cancelada', tone: 'neutral' },
  InChannel: { label: 'Envie a nota no canal', tone: 'warn' },
}

/** Situação da entrega da nota ao canal, sempre com texto. */
export function sendStatusLook(status: string) {
  return SEND_STATUS[status] ?? { label: status, tone: 'neutral' as const }
}

export const INVOICE_FROM = [
  { value: 'Paid', label: 'Pago no canal' },
  { value: 'Picked', label: 'Separado' },
] as const

/** CNPJ só com dígitos (a pessoa pode colar com pontos e barra). */
export function cnpjDigits(value: string): string {
  return value.replace(/\D/g, '')
}

/** MKT-00p2: a emissão sem clique por consentimento da conta (U-9). */
export const AUTO_INVOICE = {
  title: 'Emitir a nota sem clique',
  start: 'Autorizar a emissão sem clique',
  loadError: 'Não foi possível carregar a emissão sem clique.',
  off: 'Desligada: as notas desta conta saem só pelo botão Emitir nota.',
  effect: 'As notas dos pedidos pagos desta conta serão emitidas sem ninguém clicar. Você pode desligar quando quiser.',
  dica: 'Com a autorização, o sistema emite sozinho, a cada 10 minutos, as notas dos pedidos pagos depois de autorizar, pela mesma prévia do botão Emitir nota, até o teto do dia. O pedido que a prévia recusa fica na lista com o motivo.',
} as const

/** MKT-00p3 (U-8): o XML da nota emitida por fora pelo lojista. */
export const EXTERNAL = {
  send: 'Enviar o XML da nota',
  replace: 'Trocar o XML da nota',
  done: 'XML da nota enviado',
  confirm: 'Encaminhar mesmo assim',
  label: 'Nota emitida por fora',
  file: 'Arquivo XML da nota (até 2 MB)',
  reason: 'Motivo',
  reasonHint: 'De 10 a 300 caracteres. Fica no histórico do pedido.',
  differs: 'A nota não confere com o pedido',
  noConfirm: 'Só quem pode emitir notas no Fiscal encaminha uma nota diferente do pedido. Corrija a nota e envie de novo.',
  error: 'Não foi possível enviar o XML. Tente de novo.',
  dica: 'Quando a nota não sai pelo sistema (por exemplo, venda a outro estado para pessoa física, com DIFAL), emita a nota no seu emissor e envie aqui o XML autorizado. O sistema confere o arquivo (assinatura, CNPJ da empresa, chave, produção e protocolo de autorização) e o compara com o pedido antes de mandar ao canal. A situação da nota na SEFAZ não é consultada: a nota cancelada depois é responsabilidade de quem a emitiu.',
} as const

/** Diferenças da nota de fora com o pedido (422 `external_invoice_differs`): o texto já vem seguro do servidor. */
export function externalDifferences(fields: Record<string, string[]>): string[] {
  return fields.differences ?? []
}
