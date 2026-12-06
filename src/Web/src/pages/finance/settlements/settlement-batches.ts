import type { StatusTone } from '@/components/ui/status-chip'

/** Situação do lote (INT-14a, plano 5.2): pela conciliação das linhas. */
export const STATUS: Record<string, { label: string; tone: StatusTone }> = {
  Received: { label: 'Recebido', tone: 'info' },
  PartiallyReconciled: { label: 'Parcialmente conciliado', tone: 'warn' },
  Reconciled: { label: 'Conciliado', tone: 'ok' },
}

export const statusOf = (status: string) => STATUS[status] ?? { label: status, tone: 'neutral' as StatusTone }

/** "2026-12-05T13:00:00Z" → "Lote substituído em 05/12" (CA 5); nunca substituído: null. */
export function replacedLabel(replacedAt?: string | null): string | null {
  if (!replacedAt) return null
  const day = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', timeZone: 'America/Sao_Paulo' }).format(new Date(replacedAt))
  return `Lote substituído em ${day}`
}

/** "38 movimentos" / "1 movimento". */
export const countLabel = (count: number) => (count === 1 ? '1 movimento' : `${count} movimentos`)

/** Busca da conciliação da conta no dia do lote. */
export const reconciliationSearch = (bankAccountId: string, date: string) => ({ conta: bankAccountId, de: date, ate: date })

export const DICAS = {
  resumido: 'Um lançamento só para tudo o que a linha resume (por exemplo, os 38 repasses do dia). A conciliação liga as linhas do extrato a ele.',
  situacao: 'Recebido: nada conciliado. Parcialmente conciliado: parte das linhas já casou com o extrato. Conciliado: todas.',
  mudou: 'A linha mudou no último reenvio: o lançamento anterior foi estornado e este está pendente de conciliação.',
}
