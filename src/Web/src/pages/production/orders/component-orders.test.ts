import { describe, expect, it } from 'vitest'
import { generateVerb, initialQuantities, isOpenOrder, parentLabel, parseQuantity, selection } from './component-orders'

const line = (bomLineId: string, itemId: string, suggested: number, maxQuantity: number) => ({ bomLineId, itemId, suggested, maxQuantity, existingOrders: [] })

describe('OS dos conjuntos (CFG-05b)', () => {
  const lines = [line('l1', 'cabine', 1, 1.2), line('l2', 'porta', 10, 12), line('l3', 'quadro', 0, 1.2)]

  it('vem com a sugerida de cada linha; vindo de Fabricados em falta, só o item escolhido', () => {
    expect(initialQuantities(lines)).toEqual({ l1: '1', l2: '10', l3: '' })
    expect(initialQuantities(lines, 'porta')).toEqual({ l1: '', l2: '10', l3: '' })
  })

  it('gera só as linhas com quantidade e aponta a que passa da necessidade mais 20%', () => {
    const { chosen, over } = selection(lines, { l1: '1,5', l2: '10', l3: '' })
    expect(chosen.map((c) => c.line.bomLineId)).toEqual(['l1', 'l2'])
    expect(over.map((c) => c.line.bomLineId)).toEqual(['l1'])
    expect(generateVerb(chosen.length)).toBe('Gerar 2 OS')
  })

  it('lê a quantidade com vírgula ou ponto e ignora o inválido', () => {
    expect(parseQuantity('2,5')).toBe(2.5)
    expect(parseQuantity('2.5')).toBe(2.5)
    expect(parseQuantity('abc')).toBe(0)
    expect(parseQuantity('-1')).toBe(0)
  })

  it('rótulo da OS de origem e situação aberta', () => {
    expect(parentLabel('OS-2026-0101')).toBe('Conjunto da OS-2026-0101')
    expect(isOpenOrder('InProgress')).toBe(true)
    expect(isOpenOrder('Cancelled')).toBe(false)
  })
})
