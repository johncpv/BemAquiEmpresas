import { describe, expect, it } from 'vitest'
import { checkOf, competenceLabel, inactiveContractsOf, inactiveLabel, openingMissingOf, previousMonth, reasonLabel, statusOf, typeLabel } from './partner-closings'

describe('fechamentos do aplicativo (INT-09a)', () => {
  it('mostra a situação e o tom de cada fechamento', () => {
    expect(statusOf('AwaitingAcceptance')).toEqual({ label: 'Aguardando aceite', tone: 'info' })
    expect(statusOf('Accepted').tone).toBe('ok')
    expect(statusOf('Rejected').tone).toBe('crit')
  })

  it('traduz as conferências, os tipos e os motivos', () => {
    expect(checkOf('Warning')).toEqual({ label: 'Aviso', tone: 'warn' })
    expect(checkOf('Unavailable').label).toBe('Sem dado para conferir')
    expect(typeLabel('custo_repasse')).toBe('Custo de repasse')
    expect(typeLabel('outro')).toBe('outro')
    expect(reasonLabel('contract_not_found')).toBe('Contrato desconhecido')
  })

  it('formata a competência como mês/ano', () => {
    expect(competenceLabel('2026-11')).toBe('11/2026')
  })
})

describe('aceite do fechamento (INT-09b)', () => {
  it('traduz o motivo do saldo de abertura e a situação do contrato inativo', () => {
    expect(reasonLabel('advances_opening_missing')).toBe('Falta o saldo de abertura dos adiantamentos')
    expect(inactiveLabel('cancelled')).toBe('Cancelado')
    expect(inactiveLabel('removed')).toBe('Não está mais ligado ao aplicativo')
  })

  it('lê os contratos inativos do 409 e ignora o que não é lista', () => {
    const contracts = [{ contractExternalId: 'ctr-1', number: 'CTR-0001', status: 'completed' }]
    expect(inactiveContractsOf({ code: 'closing_contracts_inactive', contracts })).toEqual(contracts)
    expect(inactiveContractsOf({ contracts: 'x' })).toEqual([])
    expect(inactiveContractsOf(undefined)).toEqual([])
  })

  it('acha os contratos recusados por falta do saldo de abertura, com o saldo que o aplicativo mandou', () => {
    const reasons = [
      { contractExternalId: null, reasons: [{ code: 'totals_mismatch' }] },
      { contractExternalId: 'ctr-1', reasons: [{ code: 'advances_opening_missing', informed: 100 }] },
      { contractExternalId: 'ctr-2', reasons: [{ code: 'contract_not_found' }] },
    ]
    expect(openingMissingOf(reasons)).toEqual([{ contractExternalId: 'ctr-1', informed: 100 }])
  })

  it('sugere o mês anterior à competência recusada para o saldo de abertura', () => {
    expect(previousMonth('2026-11')).toBe('2026-10')
    expect(previousMonth('2026-01')).toBe('2025-12')
    expect(previousMonth('x')).toBe('x')
  })
})
