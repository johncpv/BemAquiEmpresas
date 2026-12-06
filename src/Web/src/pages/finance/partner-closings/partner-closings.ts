import type { StatusTone } from '@/components/ui/status-chip'

/** Situação do fechamento de competência do aplicativo (INT-09a; aceitar e recusar, INT-09b). */
export type ClosingStatus = 'AwaitingAcceptance' | 'Accepted' | 'Rejected'

export function statusOf(status: string): { label: string; tone: StatusTone } {
  switch (status) {
    case 'Accepted': return { label: 'Aceito', tone: 'ok' }
    case 'Rejected': return { label: 'Recusado', tone: 'crit' }
    default: return { label: 'Aguardando aceite', tone: 'info' }
  }
}

/** Situação de uma conferência do plano §5.3: ok, aviso (não recusa), ainda sem dado ou não enviada pelo aplicativo. */
export function checkOf(state: string): { label: string; tone: StatusTone } {
  switch (state) {
    case 'Ok': return { label: 'Confere', tone: 'ok' }
    case 'Warning': return { label: 'Aviso', tone: 'warn' }
    case 'Unavailable': return { label: 'Sem dado para conferir', tone: 'neutral' }
    default: return { label: 'Não enviada', tone: 'neutral' }
  }
}

/** Tipo da linha do fechamento, em português da tela. */
export const TYPE_LABELS: Record<string, string> = {
  receita: 'Receita',
  deducao_imposto: 'Dedução (imposto)',
  custo_repasse: 'Custo de repasse',
  taxa: 'Taxa',
  ajuste: 'Ajuste',
}

export const typeLabel = (type: string) => TYPE_LABELS[type] ?? type

/** Motivos estáveis da recusa (closing_rejected), em português da tela. */
const REASON_LABELS: Record<string, string> = {
  contract_not_found: 'Contrato desconhecido',
  contract_not_active: 'Contrato não ativo na competência',
  totals_mismatch: 'Soma diferente dos totais',
  advances_mismatch: 'Adiantamentos não fecham',
  account_mapping_missing: 'Tipo sem conta no mapa',
  advances_opening_missing: 'Falta o saldo de abertura dos adiantamentos',
}

export const reasonLabel = (code: string) => REASON_LABELS[code] ?? code

/** Situação do contrato que não está mais ativo no aceite (INT-09b): cancelado, concluído ou que deixou de existir para o aplicativo. */
const INACTIVE_LABELS: Record<string, string> = {
  cancelled: 'Cancelado',
  completed: 'Concluído',
  removed: 'Não está mais ligado ao aplicativo',
}

export const inactiveLabel = (status: string) => INACTIVE_LABELS[status] ?? status

/** Contratos inativos devolvidos no 409 closing_contracts_inactive do aceite. */
export interface InactiveContract {
  contractExternalId: string
  number: string
  status: string
}

export function inactiveContractsOf(data: Record<string, unknown> | undefined): InactiveContract[] {
  const list = data?.contracts
  return Array.isArray(list) ? (list as InactiveContract[]) : []
}

/** Recusa que o Financeiro resolve informando o saldo de abertura: o contrato e o saldo que o aplicativo mandou. */
export function openingMissingOf(reasons: { contractExternalId?: string | null; reasons: { code: string; informed?: number | null }[] }[]) {
  return reasons.flatMap((group) => group.reasons
    .filter((r) => r.code === 'advances_opening_missing' && group.contractExternalId)
    .map((r) => ({ contractExternalId: group.contractExternalId as string, informed: r.informed ?? null })))
}

/** "2026-11" → "11/2026". */
export function competenceLabel(competence: string): string {
  const [year, month] = competence.split('-')
  return month && year ? `${month}/${year}` : competence
}

export const DICAS = {
  competencia: 'O mês calendário do resultado. Os fechamentos de um aplicativo entram em ordem: o mês seguinte só entra depois do anterior aceito.',
  aguardando: 'O fechamento passou nas conferências e espera alguém do Financeiro aceitar. Até lá, nada entra no DRE.',
  emTransito: 'Diferença entre o que o aplicativo diz que recebeu no mês e a soma dos lotes de liquidação. É aviso: caixa e competência têm datas diferentes.',
  recusado: 'Tentativas que não passaram nas conferências. O aplicativo corrige e manda outra, com externalId novo.',
  aceite: 'Aceitar lança o resultado de cada contrato no DRE e no resultado do contrato, na competência, e trava o mês para o aplicativo. Não há reabrir: a correção é por ajuste no próximo fechamento.',
  recusa: 'Recusar não lança nada. O motivo vai para o aplicativo, que corrige e manda outro fechamento com externalId novo.',
  autoAceite: 'Com a regra ligada, o fechamento que chega com o caixa conferido com os lotes do mês, sem aviso, sem ajuste e com todos os contratos ativos é aceito sozinho e fica marcado "Aceito automaticamente". Senão, espera uma pessoa.',
  abertura: 'O saldo de adiantamentos que o cliente já tinha antes da integração com o aplicativo. Sem ele, o ERP não consegue conferir o saldo e recusa o fechamento.',
} as const

/** Mês anterior à competência ("2026-11" → "2026-10"): o saldo de abertura vale até o fim dele. */
export function previousMonth(competence: string): string {
  const [year, month] = competence.split('-').map(Number)
  if (!year || !month) return competence
  const date = new Date(Date.UTC(year, month - 2, 1))
  return `${date.getUTCFullYear()}-${String(date.getUTCMonth() + 1).padStart(2, '0')}`
}
