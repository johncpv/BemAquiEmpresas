import { describe, expect, it } from 'vitest'
import { ruleLabel, scopeLabel, statusOf, validityLabel, type PriceListLike } from './price-lists'

const base: PriceListLike = {
  kind: 'Channel', channel: 'DirectSale', allChannels: false, ruleKind: 'Fixed', isActive: true, isDefault: false, inForce: true, customerCount: 0,
}

describe('CAT-03a: rótulos das tabelas de preço', () => {
  it('regra: própria, derivada em % ou R$ e pelo custo', () => {
    expect(ruleLabel(base)).toBe('Preço próprio por produto')
    expect(ruleLabel({ ...base, ruleKind: 'BaseList', baseListName: 'Balcão', adjustPct: -8 })).toBe('Balcão − 8,00%')
    expect(ruleLabel({ ...base, ruleKind: 'BaseList', baseListName: 'Balcão', adjustAmount: 5 })).toBe('Balcão + R$ 5,00')
    expect(ruleLabel({ ...base, ruleKind: 'ReferenceCost', marginPct: 40 })).toBe('Custo de referência com margem de 40,00%')
  })

  it('para quem vale', () => {
    expect(scopeLabel({ ...base, isDefault: true, kind: 'Default' })).toBe('Todos os canais e clientes (padrão)')
    expect(scopeLabel(base)).toBe('Venda direta')
    expect(scopeLabel({ ...base, channel: 'ConnectedApp', appName: 'Conecta' })).toBe('Aplicativo conectado: Conecta')
    expect(scopeLabel({ ...base, kind: 'Promotion', allChannels: true })).toBe('Todos os canais')
    expect(scopeLabel({ ...base, kind: 'Customer', customerCount: 3 })).toBe('3 clientes')
    expect(scopeLabel({ ...base, kind: 'Customer', customerCount: 1 })).toBe('1 cliente')
  })

  it('vigência e situação', () => {
    expect(validityLabel(null, null)).toBe('Sempre')
    expect(validityLabel('2026-12-01', '2026-12-31')).toBe('De 01/12/2026 a 31/12/2026')
    expect(validityLabel('2026-12-01', null)).toBe('A partir de 01/12/2026')
    expect(statusOf({ ...base, isActive: false }, '2026-11-29')).toEqual({ tone: 'neutral', label: 'Inativa' })
    expect(statusOf({ ...base, inForce: false, validFrom: '2026-12-01' }, '2026-11-29')).toEqual({ tone: 'info', label: 'Agendada' })
    expect(statusOf({ ...base, inForce: false, validTo: '2026-11-01' }, '2026-11-29')).toEqual({ tone: 'neutral', label: 'Encerrada' })
    expect(statusOf(base, '2026-11-29')).toEqual({ tone: 'ok', label: 'Vigente' })
  })
})
