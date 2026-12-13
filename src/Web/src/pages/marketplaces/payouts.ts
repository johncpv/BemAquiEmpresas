import type { StatusTone } from '@/components/ui/status-chip'
import { formatMoney } from '@/lib/format'

/**
 * Textos e regras de tela dos Repasses (MKT-00m1). Vocabulário da revisão §6: a aba é "Repasses" ("liberação" só no detalhe, como termo do canal), a conta de
 * recebimento é "Onde o dinheiro cai", a situação sem decisão é "Repasse ainda não conferido". Os números vêm prontos do servidor.
 */
export const PAYOUTS_TITLE = 'Repasses'
export const FORECAST_TAB = 'Previsão'
export const PAYOUTS_TAB = 'Repasses'
export const PAYOUTS_EMPTY = 'Nenhum repasse ainda. O canal repassa o dinheiro algum tempo depois da entrega.'
export const PAYOUTS_ERROR = 'O relatório do canal não pôde ser lido'
export const RETRY = 'Tentar de novo'
export const NOT_READY = 'Diga onde o dinheiro deste canal cai para conferir os repasses.'
export const SET_RECEIVING = 'Definir onde o dinheiro cai'
export const DESKTOP_ONLY = 'Disponível no computador'
export const SEND_FILE = 'Enviar o arquivo do canal'
export const READ_NOW = 'Ler os repasses agora'
export const ALREADY_IMPORTED = 'Este repasse já foi importado'
export const OPEN_EXISTING = 'Abrir o repasse'
export const NO_STATEMENT = 'Nenhuma linha do extrato encontrada'
export const BY_WEEK = 'Por semana'
export const BY_PAYOUT = 'Por repasse'
export const FORECAST_EMPTY = 'Nenhum repasse previsto no período. Os pedidos pagos no canal aparecem aqui com a data em que o canal deve repassar.'
export const RECEIVING = 'Onde o dinheiro cai'
export const TOLERANCE = 'Tolerância por pedido'
export const CHOOSE_ACCOUNT_FOR = (label: string) => `Escolha a conta para lançar ${label}`
export const NEXT_STEP_CONFIRM = (n: number) => `Confirmar ${n} ${n === 1 ? 'repasse' : 'repasses'} sem diferença`
export const NEXT_STEP_SOON = 'A confirmação dos repasses chega na próxima etapa.'

export const PAYOUT_DICAS = {
  repasse: 'O dinheiro que o canal entrega numa data para a conta "Onde o dinheiro cai". Reúne várias movimentações do canal (liberações): pedidos, tarifas, estornos e saques.',
  diferenca: 'Repassado menos esperado. O esperado é o líquido do título contra o canal de cada pedido. Diferença negativa: o canal repassou menos do que o esperado.',
  tolerancia: 'Valor até o qual a diferença de um pedido não impede "Sem diferença". A diferença continua à vista, com o valor e o texto "dentro da tolerância". Vale para os repasses importados depois da mudança.',
  arquivoEnviado: 'O repasse veio de um arquivo enviado por uma pessoa, e não da leitura do sistema com o acesso da conta. O selo não sai, e a confirmação sempre vai exigir a linha do extrato e outra pessoa.',
  onde: 'A conta financeira em que o canal deposita o dinheiro (a conta do canal no próprio canal, ou o banco para onde ele transfere). É com o extrato dela que o repasse é conferido.',
} as const

export type PayoutSituationCode = 'ToCheck' | 'NoDifference' | 'WithDifference' | 'Confirmed'

const SITUATIONS: Record<PayoutSituationCode, { label: string; tone: StatusTone }> = {
  ToCheck: { label: 'Repasse ainda não conferido', tone: 'warn' },
  NoDifference: { label: 'Sem diferença', tone: 'ok' },
  WithDifference: { label: 'Com diferença', tone: 'crit' },
  Confirmed: { label: 'Confirmado', tone: 'info' },
}

/** Chip da situação (CA 15): sempre com texto; a cor só reforça. */
export function situationLook(code: string): { label: string; tone: StatusTone } {
  return SITUATIONS[code as PayoutSituationCode] ?? { label: code, tone: 'info' }
}

const MATCHES: Record<string, string> = {
  Matched: 'Sem diferença',
  WithinTolerance: 'Dentro da tolerância',
  AmountDiffers: 'Valor diferente',
  NoOrder: 'Sem pedido no sistema',
  AlreadySettled: 'Título já baixado à mão',
  Pending: 'Repasse ainda não conferido',
}

export function matchLabel(code: string): string {
  return MATCHES[code] ?? code
}

/** Diferença sempre com sinal e valor (nunca só cor): "+R$ 1,00", "−R$ 0,50", "R$ 0,00". */
export function signedMoney(value: number): string {
  if (value > 0) return `+${formatMoney(value)}`
  if (value < 0) return `−${formatMoney(-value)}`
  return formatMoney(0)
}

/** Selo do arquivo enviado por pessoa (S-10): não sai nem troca. */
export function uploadedSeal(source: string, by: string | null | undefined): string | null {
  return source === 'File' ? `arquivo enviado por ${by || 'usuário removido'}` : null
}

/** "62% já confirmado pelo repasse". */
export function coveragePhrase(percent: number | null | undefined): string | null {
  return percent == null ? null : `${percent.toLocaleString('pt-BR')}% já confirmado pelo repasse`
}

/** "7 a 13/12" (semana de segunda a domingo). */
export function weekLabel(start: string, end: string): string {
  const [, sm, sd] = start.split('-')
  const [, em, ed] = end.split('-')
  return sm === em ? `${Number(sd)} a ${ed}/${em}` : `${sd}/${sm} a ${ed}/${em}`
}

export function outcomeMessage(outcome: string, number: string): string {
  switch (outcome) {
    case 'Replaced': return `Repasse ${number} atualizado com o relatório corrigido`
    case 'Unchanged': return `Repasse ${number} já estava igual`
    case 'AfterConfirmation': return `O repasse ${number} já estava confirmado: a movimentação nova ficou como pendência`
    default: return `Repasse ${number} importado`
  }
}
