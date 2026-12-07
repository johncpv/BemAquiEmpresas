import { describe, expect, it } from 'vitest'
import type { SubscriptionUsageOverview, SubscriptionUsageView } from '@/api/generated/model'
import { billingByErpLabel, initialUsageDraft, usageDraftState, usageStatus, variationText } from './subscription-usage'

const period = (extra: Partial<SubscriptionUsageView> = {}): SubscriptionUsageView => ({
  id: 'u', competence: '2027-01-01', status: 'Reported', source: 'App', reportedAt: '2027-01-05T10:00:00Z', amount: 249.2, previousAmount: 199.3, variationPct: 25,
  billed: false, confirmedAt: null, lines: [{ subscriptionItemId: 'adm', description: 'Usuário administrativo', quantity: 3, unitPrice: 49.9, amount: 149.7 }], version: 1, ...extra,
})

const overview = (periods: SubscriptionUsageView[] = []): SubscriptionUsageOverview => ({
  items: [
    { id: 'adm', itemId: null, description: 'Usuário administrativo', quantity: 2, unitPrice: 49.9, amount: 99.8 },
    { id: 'ope', itemId: null, description: 'Usuário operacional', quantity: 5, unitPrice: 19.9, amount: 99.5 },
  ],
  byUsage: true, variationLimitPct: 30, nextCompetence: '2027-02-01', periods,
})

describe('quantidade por mês da assinatura (REC-01g)', () => {
  it('situação: cobrado vence o resto; pendente pede confirmação; sem envio vale a última', () => {
    expect(usageStatus(period({ billed: true, status: 'PendingConfirmation' })).label).toBe('Cobrado')
    expect(usageStatus(period({ status: 'PendingConfirmation' })).tone).toBe('warn')
    expect(usageStatus(period({ id: null, status: null, source: null })).label).toBe('Vale a última quantidade')
  })

  it('variação com sinal e nula sem anterior', () => {
    expect(variationText(25)).toBe('+25%')
    expect(variationText(-10.04)).toBe('−10%')
    expect(variationText(null)).toBeNull()
  })

  it('o rascunho vem com a próxima competência e a última quantidade válida (a pendente não conta)', () => {
    const d = initialUsageDraft(overview([period(), period({ id: 'p', competence: '2027-02-01', status: 'PendingConfirmation', lines: [{ subscriptionItemId: 'adm', description: '', quantity: 40, unitPrice: 49.9, amount: 1996 }] })]))
    expect(d.month).toBe('2027-02')
    expect(d.quantities).toEqual({ adm: '3', ope: '5' })
  })

  it('valida inteiro de 0 a 1.000.000 e soma o valor em centavos', () => {
    const o = overview()
    const ok = usageDraftState(o, { month: '2027-02', quantities: { adm: '3', ope: '5' } })
    expect(ok.errors).toEqual({})
    expect(ok.amount).toBe(249.2)
    expect(ok.input).toEqual({ items: [{ subscriptionItemId: 'adm', quantity: 3 }, { subscriptionItemId: 'ope', quantity: 5 }] })
    const bad = usageDraftState(o, { month: '', quantities: { adm: '2,5', ope: '-1' } })
    expect(Object.keys(bad.errors).sort()).toEqual(['adm', 'month', 'ope'])
    expect(bad.input).toBeNull()
  })
})

describe('cobrança pelo ERP (revisão A1)', () => {
  it('mostra se o ERP cobra ou se o aplicativo cobra', () => {
    expect(billingByErpLabel(true)).toBe('Ligada')
    expect(billingByErpLabel(false)).toBe('Desligada: o aplicativo cobra')
  })
})
