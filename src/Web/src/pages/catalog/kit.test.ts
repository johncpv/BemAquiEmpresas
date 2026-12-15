import { describe, expect, it } from 'vitest'
import { formatKitQuantity, kitDraftError, parseKitQuantity } from './kit'

describe('kit (CAT-09)', () => {
  it('aceita quantidade com vírgula ou ponto, até 4 casas e maior que zero', () => {
    expect(parseKitQuantity('2')).toBe(2)
    expect(parseKitQuantity('0,5')).toBe(0.5)
    expect(parseKitQuantity('1.2500')).toBe(1.25)
    expect(parseKitQuantity('0')).toBeNull()
    expect(parseKitQuantity('1,23456')).toBeNull()
    expect(parseKitQuantity('-1')).toBeNull()
  })

  it('valida a composição como o servidor', () => {
    expect(kitDraftError([])).toContain('1 a 30')
    expect(kitDraftError([{ itemId: '', label: '', quantity: '1' }])).toContain('Escolha o item')
    expect(kitDraftError([{ itemId: 'a', label: 'A', quantity: '1' }, { itemId: 'a', label: 'A', quantity: '2' }])).toContain('duas vezes')
    expect(kitDraftError([{ itemId: 'a', label: 'A', quantity: '0' }])).toContain('quantidade')
    expect(kitDraftError([{ itemId: 'a', label: 'A', quantity: '1' }, { itemId: 'b', label: 'B', quantity: '2,5' }])).toBeNull()
  })

  it('formata a quantidade sem zeros à direita', () => {
    expect(formatKitQuantity(2)).toBe('2')
    expect(formatKitQuantity(0.25)).toBe('0,25')
  })
})
