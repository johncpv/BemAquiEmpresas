import { describe, expect, it } from 'vitest'
import { type PriceFloorInfo, belowMinimumDica, priceFloorState } from './price-floor-state'

const floor = (patch: Partial<PriceFloorInfo> = {}): PriceFloorInfo => ({ belowCount: 1, requestedByYou: false, selfApproved: false, ...patch })

/** PRC-04 CA 4, 7 e 8: a faixa oferece o próximo passo certo para cada papel. */
describe('faixa do preço mínimo', () => {
  it('vendedor pede aprovação uma vez e segue editando', () => {
    expect(priceFloorState(floor({ requestedByYou: true }), { edit: true, approve: false }).action).toBe('request')
    const asked = priceFloorState(floor({ requestedByYou: true, requestedAt: '2026-11-29T12:00:00Z', requestedBy: 'Ana' }), { edit: true, approve: false })
    expect(asked.action).toBeNull()
    expect(asked.text).toContain('continuar editando')
  })

  it('quem aprova e não pediu aprova; quem pediu não aprova', () => {
    expect(priceFloorState(floor({ requestedBy: 'Ana' }), { edit: true, approve: true }).action).toBe('approve')
    expect(priceFloorState(floor({ requestedByYou: true }), { edit: true, approve: true }).text).toContain('você pediu')
    expect(priceFloorState(floor({ requestedByYou: true }), { edit: true, approve: true }).action).toBe('request')
  })

  it('aprovado mostra quem e o Autoaprovado', () => {
    const done = priceFloorState(floor({ belowCount: 2, approvedBy: 'Bruno', selfApproved: true }), { edit: true, approve: true })
    expect(done.tone).toBe('ok')
    expect(done.text).toBe('2 itens abaixo do preço mínimo: preço aprovado por Bruno (Autoaprovado: não há outro aprovador).')
  })

  it('sem acesso ao valor do mínimo (revisão M2), a dica do chip não mostra número', () => {
    expect(belowMinimumDica(null)).not.toContain('R$')
    expect(belowMinimumDica(null)).not.toMatch(/^Mínimo/)
    expect(belowMinimumDica(50)).toMatch(/^Mínimo R\$\s?50,00\. /)
  })
})
