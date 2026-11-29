import { describe, expect, it } from 'vitest'
import { chipOf, competenceLabel, monthToCompetence } from './subscription-invoices'

describe('cobranças de assinaturas', () => {
  it('traduz o chip e cai no neutro quando desconhecido', () => {
    expect(chipOf('NoSlip')).toEqual({ label: 'Sem boleto', tone: 'warn' })
    expect(chipOf('Overdue').tone).toBe('crit')
    expect(chipOf('Outro')).toEqual({ label: 'Outro', tone: 'neutral' })
  })

  it('mostra e filtra a competência pelo mês', () => {
    expect(competenceLabel('2026-11-01')).toBe('11/2026')
    expect(monthToCompetence('2026-11')).toBe('2026-11-01')
    expect(monthToCompetence('')).toBeUndefined()
  })
})
