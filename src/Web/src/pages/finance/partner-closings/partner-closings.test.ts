import { describe, expect, it } from 'vitest'
import { checkOf, competenceLabel, reasonLabel, statusOf, typeLabel } from './partner-closings'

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
