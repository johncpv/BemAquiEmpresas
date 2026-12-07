import { describe, expect, it } from 'vitest'
import type { PartnerLimitView } from '@/api/generated/model'
import { formFrom, isLoosening, limitErrors, toInput, usageText } from './partner-limits'

const money = (v: number) => `R$ ${v.toFixed(2)}`

const view: PartnerLimitView = {
  clientId: 'app-teste', appName: 'App Teste', exists: true, enabled: true, dailyCount: 10, dailyAmount: 20000, singleAmount: 5000, startsOn: null, changedAt: null,
  changedByName: null, todayCount: 3, todayAmount: 1500, pendingCount: 0, stats: null, suggestion: { dailyCount: 40, dailyAmount: 30000, singleAmount: 9000 },
  noHistoryMessage: null, valuesHidden: false, canEdit: true, canEditValues: true, canLoosen: false,
}

describe('limites de baixa automática (INT-18)', () => {
  it('formulário vem com os valores atuais ou, pelo link da pauta, com a sugestão (CA 19)', () => {
    expect(formFrom(view, false)).toEqual({ enabled: true, dailyCount: '10', dailyAmount: '20.000,00', singleAmount: '5.000,00' })
    expect(formFrom(view, true)).toEqual({ enabled: true, dailyCount: '40', dailyAmount: '30.000,00', singleAmount: '9.000,00' })
  })

  it('valida quantidade e valores, e o de uma baixa não passa do dia (CA 11)', () => {
    expect(limitErrors({ enabled: true, dailyCount: '0', dailyAmount: '100', singleAmount: '200' }, false)).toEqual({
      dailyCount: 'Informe de 1 a 100.000 baixas por dia.',
      singleAmount: 'O valor de uma baixa não pode passar do valor do dia.',
    })
    expect(limitErrors({ enabled: true, dailyCount: '5', dailyAmount: '', singleAmount: 'x' }, false)).toHaveProperty('dailyAmount')
    expect(limitErrors({ enabled: true, dailyCount: '5', dailyAmount: '', singleAmount: '' }, true)).toEqual({})
  })

  it('sem acesso ao Financeiro, os valores não vão no corpo (CA 30)', () => {
    expect(toInput({ enabled: true, dailyCount: '12', dailyAmount: '1.000,50', singleAmount: '500' }, false)).toEqual({ enabled: true, dailyCount: 12, dailyAmount: 1000.5, singleAmount: 500 })
    expect(toInput({ enabled: true, dailyCount: '12', dailyAmount: '1.000,50', singleAmount: '500' }, true)).toEqual({ enabled: true, dailyCount: 12, dailyAmount: null, singleAmount: null })
  })

  it('afrouxar é subir qualquer limite ou desligar; apertar e ligar não (CA 30)', () => {
    const base = { enabled: true, dailyCount: 10, dailyAmount: 20000, singleAmount: 5000 }
    expect(isLoosening(view, base)).toBe(false)
    expect(isLoosening(view, { ...base, dailyCount: 9 })).toBe(false)
    expect(isLoosening(view, { ...base, dailyCount: 11 })).toBe(true)
    expect(isLoosening(view, { ...base, singleAmount: 5000.01 })).toBe(true)
    expect(isLoosening(view, { ...base, enabled: false })).toBe(true)
    expect(isLoosening({ ...view, enabled: false }, base)).toBe(false)
  })

  it('uso de hoje com e sem os valores (CA 5)', () => {
    expect(usageText(view, money)).toBe('3 de 10 baixas hoje · R$ 1500.00 de R$ 20000.00')
    expect(usageText({ ...view, valuesHidden: true, todayAmount: null, dailyAmount: null }, money)).toBe('3 de 10 baixas hoje')
  })
})
