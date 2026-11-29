import { describe, expect, it } from 'vitest'
import type { SubscriptionAdjustmentView } from '@/api/generated/model'
import { adjustmentDraftState, adjustmentMonth, initialAdjustmentDraft, newAmount, parsePct } from './subscription-adjustments'

const view = (extra: Partial<SubscriptionAdjustmentView> = {}): SubscriptionAdjustmentView => ({
  id: 'a', subscriptionId: 's', contractId: 'c', planName: 'Suporte', anniversary: '2027-01-15', index: 'Ipca', indexFrom: '2025-12-01', indexTo: '2026-11-01', computedPct: 4.3,
  appliedPct: null, oldAmount: 500, proposedAmount: 521.5, newAmount: null, effectiveCompetence: null, effectiveIfConfirmedToday: '2027-02-01', confirmBy: '2027-01-11',
  status: 'Pending', reason: null, typedThreshold: 8.6, noDeflation: true, decidedAt: null, decidedByName: null, notifiedAt: null, noticeError: null, summary: '', createdAt: '2026-12-16T00:00:00Z',
  version: 1, ...extra,
})

describe('reajuste anual (REC-01d)', () => {
  it('formata o mês e calcula o novo valor como o servidor', () => {
    expect(adjustmentMonth('2027-01-01')).toBe('jan/2027')
    expect(newAmount(500, 4.3)).toBe(521.5)
    expect(newAmount(333.33, 4.35)).toBe(347.83)
    expect(parsePct('4,30')).toBe(4.3)
    expect(parsePct('4.333')).toBeNull()
    expect(parsePct('')).toBeNull()
  })

  it('o índice vem preenchido e igual a ele não pede motivo', () => {
    const a = view()
    const d = initialAdjustmentDraft(a)
    expect(d.pct).toBe('4,30')
    expect(adjustmentDraftState(a, d).errors).toEqual({})
  })

  it('diferente do índice pede motivo; acima de 2x o índice pede CONFIRMAR', () => {
    const a = view()
    expect(adjustmentDraftState(a, { pct: '5', reason: '', typed: '' }).errors.reason).toBeDefined()
    const big = adjustmentDraftState(a, { pct: '9', reason: 'Combinado', typed: '' })
    expect(big.needsTyped).toBe(true)
    expect(big.errors.typed).toBeDefined()
    expect(adjustmentDraftState(a, { pct: '9', reason: 'Combinado', typed: 'CONFIRMAR' }).errors).toEqual({})
  })

  it('índice a informar: percentual digitado com motivo; negativo só sem a cláusula', () => {
    const a = view({ computedPct: null, typedThreshold: 30 })
    expect(initialAdjustmentDraft(a).pct).toBe('')
    expect(adjustmentDraftState(a, { pct: '', reason: '', typed: '' }).errors.pct).toBeDefined()
    expect(adjustmentDraftState(a, { pct: '5', reason: 'IGP-M informado', typed: '' }).errors).toEqual({})
    expect(adjustmentDraftState(view({ computedPct: 0 }), { pct: '-1', reason: 'x', typed: '' }).errors.pct).toBeDefined()
  })
})
