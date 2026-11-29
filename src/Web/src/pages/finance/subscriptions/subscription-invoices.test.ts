import { describe, expect, it } from 'vitest'
import { actionsOf, chipOf, competenceLabel, monthToCompetence } from './subscription-invoices'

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

  it('oferece emitir com a cobrança automática desligada e só envia sem boleto depois das tentativas', () => {
    expect(actionsOf({ status: 'Generated', exhausted: false, manualBilling: true })).toEqual({ bill: 'Emitir boleto', sendWithoutSlip: false })
    expect(actionsOf({ status: 'Generated', exhausted: false, manualBilling: false })).toEqual({ bill: null, sendWithoutSlip: false })
    expect(actionsOf({ status: 'BillingPending', exhausted: false, manualBilling: false })).toEqual({ bill: 'Tentar de novo', sendWithoutSlip: false })
    expect(actionsOf({ status: 'BillingPending', exhausted: true, manualBilling: false })).toEqual({ bill: 'Tentar de novo', sendWithoutSlip: true })
    expect(actionsOf({ status: 'BillingPending', exhausted: true, noticeSentAt: '2026-11-29T10:00:00Z', manualBilling: false }).sendWithoutSlip).toBe(false)
  })
})
