import type { StatusTone } from '@/components/ui/status-chip'

/** Textos das tarifas do pedido e do título contra o canal (MKT-00l). Diz-se "Tarifas do canal", "Previsto", "Repasse"; nunca o código do canal. */
export const FEES_TITLE = 'Tarifas do canal'
export const FINANCE_TITLE = 'Financeiro'
export const FORECAST = 'Previsto'
export const FEES_TO_CONFIRM = 'Tarifas a confirmar'
export const PAYOUT_TO_CONFIRM = 'Data do repasse a confirmar'
export const FEES_EMPTY = 'O canal ainda não informou as tarifas deste pedido'
export const FEES_ERROR = 'Não foi possível carregar as tarifas.'
export const RETRY = 'Tentar de novo'
export const REFRESH_FEES = 'Atualizar tarifas'
export const REFRESH_QUEUED = 'Pedido das tarifas enviado ao canal'
export const NEXT_STEP_MARGIN = 'Ver quanto sobra neste pedido'
export const NEXT_STEP_MARGIN_SOON = 'Chega numa próxima etapa'
export const PAYOUT_OVERDUE = 'Repasse atrasado'
export const NO_RECEIVABLE = 'O título contra o canal nasce quando o pedido for pago no canal.'

export const FEE_ACCOUNTS_TITLE = 'Onde lançar cada tarifa'
export const TO_CONFIRM_WITH_ACCOUNTANT = 'A confirmar com a contadora'
export const MARK_CONFIRMED = 'Marcar como confirmado'
export const PAYOUT_DAYS = 'Dias para o repasse depois da entrega'
export const COST_CENTER = 'Centro de custo'
export const SAVE_FEE_ACCOUNTS = 'Salvar onde lançar'
export const FEE_ACCOUNTS_ERROR = 'Não foi possível carregar onde lançar cada tarifa.'
export const MOBILE_READ_ONLY = 'No celular, esta parte fica só para leitura. Use o computador para mudar.'

export const FEE_DICAS = {
  tarifas: 'O que o canal diz que vai descontar deste pedido: comissão, tarifa fixa, frete pago pelo vendedor e outras. O total do pedido menos as tarifas é o líquido que o canal vai repassar.',
  previsto: 'Valores informados pelo canal no pedido. Os valores finais chegam com o repasse e podem mudar um pouco.',
  contadora: 'As contas sugeridas são um ponto de partida. Confira com a sua contadora onde cada tarifa deve ser lançada e marque como confirmado.',
} as const

/** "Escolha a conta para lançar a comissão": o texto da linha em âmbar. */
export function chooseAccount(label: string): string {
  return `Escolha a conta para lançar a ${label.toLowerCase()}`
}

const SOURCE: Record<string, string> = {
  OrderResource: 'informada pelo canal no pedido',
  ShipmentResource: 'informada pelo canal no envio',
  PayoutReport: 'do repasse',
  Manual: 'digitada',
}

/** De onde a tarifa veio, em português. */
export function feeSourceLabel(source: string): string {
  return SOURCE[source] ?? source
}

/** Chip da situação das tarifas: informadas (previsto), a confirmar ou ainda não informadas. */
export function feesLook(state: string): { tone: StatusTone; label: string } {
  switch (state) {
    case 'Informed': return { tone: 'info', label: FORECAST }
    case 'ToConfirm': return { tone: 'warn', label: FEES_TO_CONFIRM }
    default: return { tone: 'neutral', label: 'Ainda não informadas' }
  }
}

const RECEIVABLE_STATUS: Record<string, string> = { Open: 'Aberto', PartiallyPaid: 'Recebido em parte', Paid: 'Recebido', Cancelled: 'Cancelado' }

/** Situação do título contra o canal, em português. */
export function receivableStatusLabel(status: string): string {
  return RECEIVABLE_STATUS[status] ?? status
}
