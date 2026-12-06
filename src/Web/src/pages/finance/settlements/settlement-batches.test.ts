import { describe, expect, it } from 'vitest'
import { canCheckWithoutStatement, countLabel, reconciliationSearch, replacedLabel, statementArrived, statusOf } from './settlement-batches'

describe('liquidações do aplicativo', () => {
  it('traduz a situação do lote e cai no neutro quando desconhecida', () => {
    expect(statusOf('Received')).toEqual({ label: 'Recebido', tone: 'info' })
    expect(statusOf('PartiallyReconciled').tone).toBe('warn')
    expect(statusOf('Reconciled').label).toBe('Conciliado')
    expect(statusOf('Outra')).toEqual({ label: 'Outra', tone: 'neutral' })
  })

  it('avisa a substituição com o dia em São Paulo', () => {
    expect(replacedLabel(null)).toBeNull()
    expect(replacedLabel('2026-12-05T02:30:00Z')).toBe('Lote substituído em 04/12')
    expect(replacedLabel('2026-12-05T15:00:00Z')).toBe('Lote substituído em 05/12')
  })

  it('conta os movimentos e leva à conciliação no dia do lote', () => {
    expect(countLabel(1)).toBe('1 movimento')
    expect(countLabel(38)).toBe('38 movimentos')
    expect(reconciliationSearch('c1', '2026-12-04')).toEqual({ conta: 'c1', de: '2026-12-04', ate: '2026-12-04' })
  })
})

describe('conferido sem extrato (INT-14b)', () => {
  it('rotula a situação nova', () => {
    expect(statusOf('CheckedWithoutStatement')).toEqual({ label: 'Conferido sem extrato', tone: 'ok' })
  })

  it('só oferece a conferência na conta de gateway sem extrato e sem conciliação', () => {
    expect(canCheckWithoutStatement({ gatewayWithoutStatement: true, status: 'Received' })).toBe(true)
    expect(canCheckWithoutStatement({ gatewayWithoutStatement: false, status: 'Received' })).toBe(false)
    expect(canCheckWithoutStatement({ gatewayWithoutStatement: true, status: 'PartiallyReconciled' })).toBe(false)
    expect(canCheckWithoutStatement({ gatewayWithoutStatement: true, status: 'CheckedWithoutStatement' })).toBe(false)
  })
})

describe('extrato que chega depois da conferência (INT-14b)', () => {
  it('avisa quando a conferência deixou de valer', () => {
    expect(statementArrived({ checkedWithoutStatementAt: '2026-12-10T12:00:00Z', status: 'Received' })).toBe(true)
    expect(statementArrived({ checkedWithoutStatementAt: '2026-12-10T12:00:00Z', status: 'CheckedWithoutStatement' })).toBe(false)
    expect(statementArrived({ checkedWithoutStatementAt: null, status: 'Received' })).toBe(false)
  })
})
