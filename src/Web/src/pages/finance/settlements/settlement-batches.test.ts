import { describe, expect, it } from 'vitest'
import { countLabel, reconciliationSearch, replacedLabel, statusOf } from './settlement-batches'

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
