import { describe, expect, it } from 'vitest'
import { type TermsDraft, termsBody, termsErrors, totalsLines } from './subscriptions'

const draft = (over: Partial<TermsDraft> = {}): TermsDraft => ({
  monthlyAmount: '450', dueDay: '10', startMode: 'Approval', startDate: '', triggerEvent: '', triggerStageCode: '', fidelityMonths: '12', freeMonths: '0',
  firstMonthMode: 'Full', adjustmentIndex: 'Ipca', adjustmentFixedPct: null, earlyCancelFeePct: '30', noticeDays: '30', ...over,
})

describe('condições da assinatura (REC-01a)', () => {
  it('padrões propostos passam sem erro', () => {
    expect(termsErrors(draft(), false, '2026-11-28')).toEqual({})
  })

  it('erros no campo, com as regras do servidor (CA 3)', () => {
    expect(termsErrors(draft({ dueDay: '29' }), false, '2026-11-28')).toHaveProperty('dueDay')
    expect(termsErrors(draft({ monthlyAmount: '0' }), false, '2026-11-28')).toHaveProperty('monthlyAmount')
    expect(termsErrors(draft({ freeMonths: '13' }), false, '2026-11-28')).toHaveProperty('freeMonths')
    expect(termsErrors(draft({ earlyCancelFeePct: null }), false, '2026-11-28')).toHaveProperty('earlyCancelFeePct')
    expect(termsErrors(draft({ fidelityMonths: '0', earlyCancelFeePct: null }), false, '2026-11-28')).toEqual({})
    expect(termsErrors(draft({ startMode: 'Date', startDate: '2026-11-27' }), false, '2026-11-28')).toHaveProperty('startDate')
    expect(termsErrors(draft({ startMode: 'Event', triggerEvent: 'Delivered' }), false, '2026-11-28')).toHaveProperty('startMode')
    expect(termsErrors(draft({ startMode: 'Event', triggerEvent: 'StageCompleted' }), true, '2026-11-28')).toHaveProperty('triggerStageCode')
    expect(termsErrors(draft({ adjustmentIndex: 'Fixed' }), false, '2026-11-28')).toHaveProperty('adjustmentFixedPct')
  })

  it('o corpo limpa os campos que não valem no modo', () => {
    const body = termsBody(draft({ startDate: '2026-12-01', triggerEvent: 'Delivered', adjustmentFixedPct: '5' }), 7)
    expect(body).toMatchObject({ monthlyAmount: 450, dueDay: 10, startDate: null, triggerEvent: null, triggerStageCode: null, adjustmentFixedPct: null, version: 7 })
    expect(termsBody(draft({ startMode: 'Event', triggerEvent: 'StageCompleted', triggerStageCode: 'B' }), 1)).toMatchObject({ triggerEvent: 'StageCompleted', triggerStageCode: 'B' })
  })

  it('totais separados: à vista/marcos e mensalidade nunca somados (CA 4)', () => {
    expect(totalsLines(1000, 0)).toEqual([{ label: 'Preço total', value: 1000 }])
    expect(totalsLines(80000, 900)).toEqual([{ label: 'À vista/marcos', value: 80000 }, { label: 'Mensalidade', value: 900 }])
  })
})
