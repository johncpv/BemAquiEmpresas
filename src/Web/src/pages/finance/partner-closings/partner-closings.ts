import type { StatusTone } from '@/components/ui/status-chip'

/** Situação do fechamento de competência do aplicativo (INT-09a; aceitar e recusar são da INT-09b). */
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
}

export const reasonLabel = (code: string) => REASON_LABELS[code] ?? code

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
} as const
