import type { PartnerPendingBatchItem, PartnerPendingOperationRow } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'

/** Teto do lote de aprovação, igual ao do servidor (CA 8). */
export const MAX_BATCH = 100

/** Tamanho máximo do texto interno da recusa (CA 9). */
export const MAX_NOTE = 300

/** Vazio da fila (CA 18). */
export const EMPTY_TEXT = 'Nenhuma baixa aguardando.'

/** Códigos da recusa que vão ao aplicativo (CA 9); o texto interno não sai do ERP. */
export const REJECT_CODES: readonly { code: string; label: string }[] = [
  { code: 'not_recognized', label: 'Recebimento não reconhecido' },
  { code: 'duplicate', label: 'Recebimento em duplicidade' },
  { code: 'wrong_amount', label: 'Valor diferente do recebido' },
  { code: 'other', label: 'Outro motivo' },
]

/** Filtro de situação: a fila abre nas que aguardam. */
export const STATUS_FILTERS: readonly { value: string; label: string }[] = [
  { value: 'pending_approval', label: 'Aguardando aprovação' },
  { value: 'approved', label: 'Aprovadas' },
  { value: 'rejected', label: 'Recusadas' },
  { value: 'not_executed', label: 'Não executadas' },
]

export function statusTone(status: string): StatusTone {
  switch (status) {
    case 'pending_approval':
      return 'warn'
    case 'approved':
      return 'ok'
    case 'not_executed':
      return 'crit'
    default:
      return 'neutral'
  }
}

/** Erro da recusa (CA 9): código da lista e texto interno obrigatório, até 300 caracteres. */
export function rejectError(code: string, note: string): string | null {
  if (!REJECT_CODES.some((c) => c.code === code)) return 'Escolha o motivo que vai ao aplicativo.'
  const text = note.trim()
  if (text === '') return 'Escreva o motivo interno da recusa.'
  if (text.length > MAX_NOTE) return `O motivo interno tem no máximo ${MAX_NOTE} caracteres.`
  return null
}

/** "O que falta do teto hoje" (CA 18), ou nada com o teto desligado. */
export function remainingText(row: PartnerPendingOperationRow, format: (value: number) => string): string | null {
  if (row.remainingCount == null) return null
  const count = row.remainingCount === 1 ? '1 baixa' : `${row.remainingCount} baixas`
  return row.remainingAmount == null ? `Restam ${count} hoje` : `Restam ${count} e ${format(row.remainingAmount)} hoje`
}

/** Resumo do lote (CA 8): quantas aprovadas e quantas não executadas ou barradas, com o motivo de cada uma. */
export function batchSummary(items: readonly PartnerPendingBatchItem[]): { text: string; failures: PartnerPendingBatchItem[] } {
  const approved = items.filter((i) => i.status === 'approved').length
  const failures = items.filter((i) => i.status !== 'approved')
  const head = approved === 1 ? '1 operação aprovada' : `${approved} operações aprovadas`
  return { text: failures.length === 0 ? `${head}.` : `${head}; ${failures.length} não ${failures.length === 1 ? 'passou' : 'passaram'}.`, failures }
}

/** Seleção do lote: só as que aguardam, até o teto. */
export function selectable(rows: readonly PartnerPendingOperationRow[]): string[] {
  return rows.filter((r) => r.status === 'pending_approval').slice(0, MAX_BATCH).map((r) => r.id)
}
