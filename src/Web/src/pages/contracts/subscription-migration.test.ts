import { describe, expect, it } from 'vitest'
import type { MigrationTitle, SubscriptionMigrationProposal } from '@/api/generated/model'
import { acceptSuggestions, draftErrors, initialDraft, isFutureOpen, migrationBody, monthLabel } from './subscription-migration'

const title = (id: string, due: string, suggested: string | null, extra: Partial<MigrationTitle> = {}): MigrationTitle => ({
  receivableId: id, number: `CR-${id}`, description: 'Mensalidade', origin: 'Contract', fromContract: true, status: 'Open', dueDate: due, amount: 450, balance: 450,
  hasBillingSlip: false, blocker: null, suggestedCompetence: suggested, ...extra,
})

const proposal = (titles: MigrationTitle[]): SubscriptionMigrationProposal => ({
  contractId: 'c', contractNumber: 'CTR-2026-0001', partyId: 'p', partyName: 'BlockWay', monthlyAmount: 450, dueDay: 10, startDate: '2026-06-01', fidelityMonths: 12,
  adjustmentIndex: 'Ipca', earlyCancelFeePct: 30, noticeDays: 30, titles, plans: [{ id: 'plan', code: 'PLN-1', name: 'Suporte' }], blocker: null,
})

describe('assistente "Transformar em assinatura" (REC-01c)', () => {
  it('propõe os campos e deixa todo vínculo desmarcado até o usuário confirmar', () => {
    const d = initialDraft(proposal([title('a', '2026-11-10', '2026-11-01'), title('b', '2026-12-10', null, { blocker: 'Título cancelado' })]))
    expect(d.itemId).toBe('plan')
    expect(d.monthlyAmount).toBe('450.00')
    expect(d.links.a).toEqual({ checked: false, month: '2026-11', collectManually: false })
    expect(d.links.b).toBeUndefined()
    expect(draftErrors(d).links).toBe('Marque ao menos um título.')
  })

  it('marca as sugestões, recusa duas na mesma competência e monta o corpo', () => {
    const titles = [title('a', '2026-11-10', '2026-11-01'), title('b', '2026-11-25', null)]
    let d = acceptSuggestions(initialDraft(proposal(titles)), titles)
    expect(d.links.a.checked).toBe(true)
    expect(d.links.b.checked).toBe(false)
    expect(draftErrors(d)).toEqual({})
    d = { ...d, links: { ...d.links, b: { ...d.links.b, checked: true } } }
    expect(draftErrors(d).links).toMatch(/mesma competência/)
    d = { ...d, links: { ...d.links, b: { checked: true, month: '2026-12', collectManually: true } } }
    expect(migrationBody(d, '2027-01-01')).toEqual({
      terms: { itemId: 'plan', monthlyAmount: 450, dueDay: 10, startDate: '2026-06-01', fidelityMonths: 12 },
      links: [{ receivableId: 'a', competence: '2026-11-01', collectManually: false }, { receivableId: 'b', competence: '2026-12-01', collectManually: true }],
      confirmedBillingStart: '2027-01-01',
    })
  })

  it('pergunta o que fazer só no título aberto de mês futuro', () => {
    expect(isFutureOpen(title('a', '2026-12-10', null), '2026-11-29')).toBe(true)
    expect(isFutureOpen(title('a', '2026-12-10', null, { status: 'Paid' }), '2026-11-29')).toBe(false)
    expect(isFutureOpen(title('a', '2026-10-10', null), '2026-11-29')).toBe(false)
    expect(monthLabel('2026-12')).toBe('12/2026')
  })
})
