import { describe, expect, it } from 'vitest'
import { accountAllowed, pendingText, rowStatus } from './partner-account-map'

const account = (dreGroup: string, over: Partial<{ isActive: boolean; acceptsEntries: boolean }> = {}) => ({ isActive: true, acceptsEntries: true, dreGroup, ...over })

describe('mapa de contas do aplicativo (INT-13)', () => {
  it('Liquidação só aceita conta Fora da DRE e Fechamento só conta de resultado (CA 4)', () => {
    expect(accountAllowed('Settlement', account('OutsideDre'))).toBe(true)
    expect(accountAllowed('Settlement', account('GrossRevenue'))).toBe(false)
    expect(accountAllowed('Closing', account('GrossRevenue'))).toBe(true)
    expect(accountAllowed('Closing', account('OutsideDre'))).toBe(false)
    expect(accountAllowed('Receivable', account('OutsideDre'))).toBe(true)
    expect(accountAllowed('Receivable', { ...account('GrossRevenue'), type: 'Revenue' })).toBe(true)
    expect(accountAllowed('Receivable', { ...account('OperatingExpenses'), type: 'Expense' })).toBe(false)
  })

  it('conta inativa ou agrupadora nunca entra', () => {
    expect(accountAllowed('Receivable', account('GrossRevenue', { isActive: false }))).toBe(false)
    expect(accountAllowed('Receivable', account('GrossRevenue', { acceptsEntries: false }))).toBe(false)
  })

  it('pendente mostra o dia e o mês do envio, no fuso de São Paulo (CA 3)', () => {
    expect(pendingText('2026-12-05T15:00:00Z')).toBe('Pendente: o aplicativo enviou em 05/12')
    expect(pendingText('2026-12-06T01:30:00Z')).toBe('Pendente: o aplicativo enviou em 05/12')
  })

  it('cada situação tem chip próprio, com texto (CA 1 e 8)', () => {
    expect(rowStatus({ status: 'mapped', accountInactive: false }).chip).toBe('Mapeado')
    expect(rowStatus({ status: 'suggested', accountInactive: false })).toEqual({ chip: 'A confirmar com a contadora', tone: 'warn' })
    expect(rowStatus({ status: 'empty', accountInactive: false }).chip).toBe('Sem mapa')
    expect(rowStatus({ status: 'pending', pendingSince: '2026-12-05T15:00:00Z', accountInactive: false }).tone).toBe('crit')
    expect(rowStatus({ status: 'mapped', accountInactive: true }).chip).toBe('Conta inativa')
    expect(rowStatus({ status: 'mapped', accountInactive: false, costCenterInactive: true }).chip).toBe('Centro inativo')
  })
})
