import type { StatusTone } from '@/components/ui/status-chip'

/** Chip da cobrança da competência (REC-01b): o texto da tela e o tom semântico. */
export const CHIPS: Record<string, { label: string; tone: StatusTone }> = {
  Generated: { label: 'Gerado', tone: 'info' },
  Billed: { label: 'Boleto enviado', tone: 'ok' },
  NoSlip: { label: 'Sem boleto', tone: 'warn' },
  Paid: { label: 'Paga', tone: 'ok' },
  Courtesy: { label: 'Cortesia', tone: 'neutral' },
  Overdue: { label: 'Em atraso', tone: 'crit' },
}

export const chipOf = (chip: string) => CHIPS[chip] ?? { label: chip, tone: 'neutral' as StatusTone }

/** "2026-11-01" → "11/2026". */
export const competenceLabel = (iso: string) => `${iso.slice(5, 7)}/${iso.slice(0, 4)}`

/** "2026-11" (input month) → "2026-11-01" para o filtro; vazio = sem filtro. */
export const monthToCompetence = (month: string) => (month ? `${month}-01` : undefined)

export const DICAS = {
  competencia: 'Mês a que a mensalidade se refere. O título sai alguns dias antes do vencimento, conforme a antecedência.',
  proporcional: 'No 1º mês proporcional, o valor é a mensalidade vezes os dias de uso dividido pelos dias do mês.',
  cortesia: 'Mês de carência do contrato: não gera título nem boleto, mas conta para a fidelidade.',
}
