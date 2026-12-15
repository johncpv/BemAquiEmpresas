import { describe, expect, it } from 'vitest'
import { REASON_MAX, competenceLabel, initialPlanChange, lifecycleActions, parseAmount, planChangeProblems, requestedOnMin } from './subscription-lifecycle'

const all = { canSuspend: true, canResume: false, canChangePlan: true, canCancel: true, canUndoCancel: false }

describe('ciclo de vida da assinatura (REC-01e)', () => {
  it('mostra só as ações que o estado e a permissão permitem', () => {
    expect(lifecycleActions(all, { edit: true, approve: false, cancel: false })).toEqual(['changePlan', 'suspend'])
    expect(lifecycleActions(all, { edit: false, approve: false, cancel: true })).toEqual(['cancel'])
    expect(lifecycleActions({ ...all, canSuspend: false, canResume: true }, { edit: true, approve: true, cancel: true })).toEqual(['changePlan', 'resume', 'cancel'])
    expect(lifecycleActions({ canSuspend: false, canResume: false, canChangePlan: false, canCancel: false, canUndoCancel: true }, { edit: true, approve: false, cancel: true })).toEqual([])
    expect(lifecycleActions(null, { edit: true, approve: true, cancel: true })).toEqual([])
  })

  it('rascunho da troca nasce com o vigente e aponta o que falta', () => {
    const d = initialPlanChange({ itemId: null, currentAmount: 530.85, fidelityMonths: 12, autoRenew: true })
    expect(d.monthlyAmount).toBe('530,85')
    expect(parseAmount(d.monthlyAmount)).toBe(530.85)
    expect(planChangeProblems(d, '2026-11-30')).toEqual(['Informe o motivo da troca.'])
    expect(planChangeProblems({ ...d, reason: 'Upgrade', autoRenew: false, endsOn: '2026-11-30' }, '2026-11-30')).toEqual(['Sem renovação automática, informe o fim do prazo (depois de hoje).'])
    expect(planChangeProblems({ ...d, reason: 'x', monthlyAmount: '0', fidelityMonths: '61' }, '2026-11-30')).toHaveLength(2)
  })

  it('lê valor em reais e mostra a competência', () => {
    expect(parseAmount('1.234,56')).toBe(1234.56)
    expect(parseAmount('800')).toBe(800)
    expect(parseAmount('-1')).toBeNull()
    expect(parseAmount('abc')).toBeNull()
    expect(competenceLabel('2027-01-01')).toBe('jan/2027')
    expect(competenceLabel(null)).toBe('-')
  })
  it('limita a data do pedido a 3 dias atrás para quem não aprova e o motivo a 200 caracteres (revisão)', () => {
    expect(requestedOnMin('2026-03-02', false)).toBe('2026-02-27')
    expect(requestedOnMin('2026-03-02', true)).toBeUndefined()
    const d = { ...initialPlanChange({ currentAmount: 500, fidelityMonths: 12, autoRenew: true }), monthlyAmount: '600,00', reason: 'a'.repeat(REASON_MAX + 1) }
    expect(planChangeProblems(d, '2026-03-02')).toContain(`O motivo vai até ${REASON_MAX} caracteres.`)
    expect(planChangeProblems({ ...d, reason: 'a'.repeat(REASON_MAX) }, '2026-03-02')).toEqual([])
  })
})
