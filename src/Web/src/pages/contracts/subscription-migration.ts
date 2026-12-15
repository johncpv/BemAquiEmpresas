import type { MigrationTitle, ReceivableStatus, SubscriptionMigrationInput, SubscriptionMigrationProposal } from '@/api/generated/model'

/** REC-01c: regras do assistente "Transformar em assinatura" no front (o servidor confere tudo de novo e calcula a prévia). */

export const MIGRATION_DICAS = {
  competencia: 'O mês a que a mensalidade se refere. Cada competência tem uma única cobrança: o título lançado à mão ou o gerado pelo ERP.',
  cobrarExistente: 'O título continua como está, com a régua de cobrança de sempre. O ERP não gera outro para esse mês.',
  naoEnviar: 'O financeiro cuida desse mês à mão: a régua não manda lembrete desse título e o ERP não gera outro.',
} as const

export const RECEIVABLE_STATUS_LABEL: Record<ReceivableStatus, string> = {
  Planned: 'Previsto',
  Open: 'Aberto',
  PartiallyPaid: 'Pago em parte',
  Paid: 'Pago',
  Cancelled: 'Cancelado',
}

export const MIGRATION_STEPS = ['Plano', 'Títulos', 'Prévia', 'Confirmar'] as const

/** Vínculo em edição: marcado ou não, a competência (aaaa-mm) e o modo da competência futura aberta. */
export interface LinkDraft {
  checked: boolean
  month: string
  collectManually: boolean
}

export interface MigrationDraft {
  itemId: string
  /** Normalizado ("450.00"), como o MoneyInput entrega. */
  monthlyAmount: string | null
  dueDay: string
  startDate: string
  fidelityMonths: string
  links: Record<string, LinkDraft>
}

/** "2026-12-01" → "2026-12" (valor do campo mês). */
export const toMonth = (iso: string) => iso.slice(0, 7)

/** "2026-12" → "12/2026". */
export function monthLabel(value: string): string {
  const [y, m] = value.split('-')
  return `${m}/${y}`
}

/**
 * Rascunho inicial (CA 1 e 2): campos da proposta e os vínculos com a competência sugerida, **desmarcados** — nada é vinculado sem o usuário confirmar.
 * Título bloqueado (cancelado, implantação, já ligado) fica fora.
 */
export function initialDraft(p: SubscriptionMigrationProposal): MigrationDraft {
  const links: Record<string, LinkDraft> = {}
  for (const t of p.titles) {
    if (t.blocker || !t.dueDate) continue
    links[t.receivableId] = { checked: false, month: toMonth(t.suggestedCompetence ?? t.dueDate), collectManually: false }
  }
  return {
    itemId: p.plans.length === 1 ? p.plans[0].id : '',
    monthlyAmount: p.monthlyAmount == null ? null : p.monthlyAmount.toFixed(2),
    dueDay: String(p.dueDay),
    startDate: p.startDate,
    fidelityMonths: String(p.fidelityMonths),
    links,
  }
}

/** Marca de uma vez as sugestões (o usuário ainda confere linha a linha). */
export function acceptSuggestions(draft: MigrationDraft, titles: readonly MigrationTitle[]): MigrationDraft {
  const links = { ...draft.links }
  for (const t of titles) {
    if (t.suggestedCompetence && links[t.receivableId]) links[t.receivableId] = { ...links[t.receivableId], checked: true, month: toMonth(t.suggestedCompetence) }
  }
  return { ...draft, links }
}

/** Título aberto de mês futuro: pede a escolha "cobrar pelo título existente" ou "não enviar nada" (CA 5). */
export function isFutureOpen(t: MigrationTitle, today: string): boolean {
  return (t.status === 'Open' || t.status === 'PartiallyPaid') && !!t.dueDate && t.dueDate >= today
}

/** Erros que dá para mostrar antes de ir ao servidor. */
export function draftErrors(d: MigrationDraft): Record<string, string> {
  const errors: Record<string, string> = {}
  if (!d.itemId) errors.itemId = 'Escolha o plano.'
  if (!d.monthlyAmount || !(Number(d.monthlyAmount) > 0)) errors.monthlyAmount = 'Informe a mensalidade, maior que zero.'
  const day = Number(d.dueDay)
  if (!Number.isInteger(day) || day < 1 || day > 28) errors.dueDay = 'O dia de vencimento vai de 1 a 28.'
  if (!d.startDate) errors.startDate = 'Informe o início.'
  const fidelity = Number(d.fidelityMonths)
  if (!Number.isInteger(fidelity) || fidelity < 0 || fidelity > 60) errors.fidelityMonths = 'A fidelidade vai de 0 a 60 meses.'
  const months = Object.values(d.links).filter((l) => l.checked).map((l) => l.month)
  if (months.length === 0) errors.links = 'Marque ao menos um título.'
  else if (new Set(months).size !== months.length) errors.links = 'Dois títulos na mesma competência: deixe só um marcado.'
  return errors
}

/** Corpo da prévia e da criação; <c>confirmedBillingStart</c> só na criação (o "a partir de" que o usuário viu). */
export function migrationBody(d: MigrationDraft, confirmedBillingStart?: string): SubscriptionMigrationInput {
  return {
    terms: {
      itemId: d.itemId,
      monthlyAmount: Number(d.monthlyAmount ?? 0),
      dueDay: Number(d.dueDay),
      startDate: d.startDate,
      fidelityMonths: Number(d.fidelityMonths),
    },
    links: Object.entries(d.links)
      .filter(([, l]) => l.checked)
      .map(([receivableId, l]) => ({ receivableId, competence: `${l.month}-01`, collectManually: l.collectManually })),
    confirmedBillingStart: confirmedBillingStart ?? null,
  }
}
