import type { StatusTone } from '@/components/ui/status-chip'
import { useNavigation } from '@/navigation/navigation-context'

/** Texto do vazio da aba Saúde (INT-15 CA 6). */
export const HEALTH_EMPTY_TEXT = 'Ainda não recebemos nada deste aplicativo.'

/** Prazo do lote (CA 2): padrão, mínimo e máximo, iguais aos do servidor. */
export const MISSING_BATCH_DEFAULT = 2
export const MISSING_BATCH_MIN = 1
export const MISSING_BATCH_MAX = 10

/** Gravidade do item → cor do chip (cor semântica, nunca a de acento). */
export function severityTone(severity: string): StatusTone {
  if (severity === 'Critical') return 'crit'
  if (severity === 'Warning') return 'warn'
  return 'info'
}

/** Conferência do plano §5.3 (CA 5): "Confere" ou a diferença em valor; sem acesso ao Financeiro, só "Diferença". */
export function checkChip(check: { state: string; difference?: number | null }, money: (value: number) => string): { chip: string; tone: StatusTone } {
  switch (check.state) {
    case 'Ok':
      return { chip: 'Confere', tone: 'ok' }
    case 'Difference':
      return { chip: check.difference != null ? `Diferença de ${money(check.difference)}` : 'Diferença', tone: 'crit' }
    case 'NotSent':
      return { chip: 'Não enviado', tone: 'neutral' }
    default:
      return { chip: 'Sem dado ainda', tone: 'neutral' }
  }
}

/** Situação do último lote (INT-14a e INT-14b). */
export const BATCH_STATUS_LABELS: Record<string, string> = {
  Received: 'Recebido',
  PartiallyReconciled: 'Parcialmente conciliado',
  Reconciled: 'Conciliado',
  CheckedWithoutStatement: 'Conferido sem extrato',
}

/** "Falta o lote de dd/mm" (CA 2), com os demais dias resumidos. */
export function missingText(dates: readonly string[]): string | null {
  if (dates.length === 0) return null
  const [, m, d] = dates[0].split('-')
  const first = `${d}/${m}`
  if (dates.length === 1) return `Falta o lote de ${first}`
  return `Falta o lote de ${first} e de mais ${dates.length - 1} ${dates.length === 2 ? 'dia' : 'dias'}`
}

/** "Há 3 dias úteis sem lote"; nada quando o último lote é de hoje. */
export function daysWithoutText(days: number): string | null {
  if (days <= 0) return null
  return days === 1 ? '1 dia útil sem lote' : `${days} dias úteis sem lote`
}

/** Situação do último fechamento (INT-09a e INT-09b). */
export const CLOSING_STATUS_LABELS: Record<string, string> = {
  AwaitingAcceptance: 'Aguardando aceite',
  Accepted: 'Aceito',
  Rejected: 'Recusado',
}

/** "2026-11" → "11/2026". */
export function competenceLabel(value: string | null | undefined): string | null {
  if (!value) return null
  const [y, m] = value.split('-')
  return `${m}/${y}`
}

/** Valida o prazo digitado (CA 2): inteiro de 1 a 10. */
export function deadlineError(text: string): string | null {
  const n = Number(text)
  if (!Number.isInteger(n) || n < MISSING_BATCH_MIN || n > MISSING_BATCH_MAX) return 'Informe um prazo de 1 a 10 dias úteis.'
  return null
}

/** Item com link interno da própria aba (`#ultimas-recusas`) rola até a seção; os outros abrem a tela dona. */
export function isAnchor(link: string): boolean {
  return link.startsWith('#')
}

/** Quem vê os valores e quem altera o prazo, pelo menu (o servidor confere de novo). */
export function useHealthAccess(): { canView: boolean } {
  const { all } = useNavigation()
  const m = all.find((x) => x.code === 'partner_apps')
  return { canView: !!m && !m.locked && m.actions.includes('view') }
}
