import type { StatusTone } from '@/components/ui/status-chip'
import { useNavigation } from '@/navigation/navigation-context'

/** Caminhos do mapa de contas (INT-13 CA 1): o nome do enum do servidor e o rótulo da tela. */
export const MAP_PATHS = [
  { path: 'Receivable', label: 'Título', help: 'Cobrança de um cliente: qualquer conta que receba lançamento.' },
  { path: 'Settlement', label: 'Liquidação', help: 'Dinheiro que entrou e saiu da conta: só contas do grupo Fora da DRE.' },
  { path: 'Closing', label: 'Fechamento', help: 'Resultado do mês: só contas de resultado.' },
] as const

export type MapPath = (typeof MAP_PATHS)[number]['path']

/** Rótulo de cada tipo de linha (os códigos são os da API; o parceiro os conhece). */
export const LINE_TYPE_LABELS: Record<string, string> = {
  receita_propria: 'Receita própria',
  repasse_terceiros: 'Repasse a terceiros',
  recebimento: 'Recebimento',
  adiantamento_cliente: 'Adiantamento de cliente',
  taxa_gateway: 'Taxa do meio de pagamento',
  ajuste: 'Ajuste',
  receita: 'Receita',
  deducao_imposto: 'Dedução de imposto',
  custo_repasse: 'Custo de repasse',
  taxa: 'Taxa',
}

export const CATEGORY_PATTERN = /^[a-z][a-z0-9_]{0,39}$/
export const ACCOUNT_KEY_PATTERN = /^[a-z][a-z0-9_]{0,39}$/
export const DOUBLE_COUNT_CODE = 'double_count_risk'
export const DOUBLE_COUNT_TITLE = 'Risco de contar duas vezes'
export const MAP_READ_ONLY_TEXT = 'Para alterar o mapa é preciso poder editar aplicativos parceiros e o Financeiro.'

/** Conta que o caminho aceita (CA 4): Liquidação só Fora da DRE; Fechamento só resultado; Título receita ou Fora da DRE. */
export function accountAllowed(path: string, account: { isActive: boolean; acceptsEntries: boolean; dreGroup: string; type?: string }): boolean {
  if (!account.isActive || !account.acceptsEntries) return false
  if (path === 'Settlement') return account.dreGroup === 'OutsideDre'
  if (path === 'Closing') return account.dreGroup !== 'OutsideDre'
  // Título: conta de receita ou Fora da DRE (ADR 0058 §10).
  return account.type === 'Revenue' || account.dreGroup === 'OutsideDre'
}

/** "Pendente: o aplicativo enviou em dd/mm" (CA 3), no fuso de São Paulo. */
export function pendingText(iso: string): string {
  const day = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', timeZone: 'America/Sao_Paulo' }).format(new Date(iso))
  return `Pendente: o aplicativo enviou em ${day}`
}

export interface RowStatus {
  chip: string
  tone: StatusTone
}

/** Chip da linha por situação (CA 1, 3 e 8). */
export function rowStatus(row: { status: string; pendingSince?: string | null; accountInactive: boolean; costCenterInactive?: boolean }): RowStatus {
  if (row.accountInactive) return { chip: 'Conta inativa', tone: 'crit' }
  if (row.costCenterInactive) return { chip: 'Centro inativo', tone: 'crit' }
  switch (row.status) {
    case 'mapped':
      return { chip: 'Mapeado', tone: 'ok' }
    case 'suggested':
      return { chip: 'A confirmar com a contadora', tone: 'warn' }
    case 'proposal':
      return { chip: 'Sugestão, ainda não usada', tone: 'info' }
    case 'pending':
      return { chip: row.pendingSince ? pendingText(row.pendingSince) : 'Pendente', tone: 'crit' }
    default:
      return { chip: 'Sem mapa', tone: 'neutral' }
  }
}

/** Quem pode ver e quem pode alterar o mapa (CA 1): as duas permissões, `partner_apps` e `finance`. */
export function useMapAccess(): { canView: boolean; canEdit: boolean } {
  const { all } = useNavigation()
  const has = (code: string, action: string) => {
    const m = all.find((x) => x.code === code)
    return !!m && !m.locked && m.actions.includes(action)
  }
  return { canView: has('partner_apps', 'view') && has('finance', 'view'), canEdit: has('partner_apps', 'edit') && has('finance', 'edit') }
}
