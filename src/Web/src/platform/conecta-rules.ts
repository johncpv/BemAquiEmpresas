import type { ConectaRegistrationRow } from '@/api/generated/model'

/**
 * Confirmação pendente vencida (revisão de segurança B1 da INT-05): passou do prazo do Conecta sem confirmar. Na rotação, o hash pendente deixa
 * de valer no servidor; em qualquer caso, a tela mostra "Confirmação vencida: rotacione".
 */
export function isConfirmationExpired(row: Pick<ConectaRegistrationRow, 'status' | 'confirmBefore'>, now: Date = new Date()): boolean {
  return row.status === 'Pending' && !!row.confirmBefore && new Date(row.confirmBefore).getTime() <= now.getTime()
}
