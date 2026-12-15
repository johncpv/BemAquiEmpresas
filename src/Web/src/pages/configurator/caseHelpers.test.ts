import { describe, expect, it } from 'vitest'
import { casesSummary, failingCases, formatCaseQuantity, formatDifference, needsChoice, simulateHintWithCases } from './caseHelpers'

describe('casos de teste (CFG-02c)', () => {
  it('conta os casos passando no passo Simular do roteiro', () => {
    expect(casesSummary(0, null)).toBe('')
    expect(casesSummary(1, 1)).toBe('1 de 1 caso de teste passando')
    expect(casesSummary(4, 3)).toBe('3 de 4 casos de teste passando')
    expect(casesSummary(2, null)).toBe('2 casos de teste (rode para conferir)')
  })

  it('usa a contagem de cenários só quando não há caso de teste', () => {
    expect(simulateHintWithCases(0, null, 'nenhum cenário')).toBe('nenhum cenário')
    expect(simulateHintWithCases(2, 2, 'nenhum cenário')).toBe('2 de 2 casos de teste passando')
  })

  it('pede a escolha do esperado só quando a lista colada difere do calculado', () => {
    expect(needsChoice({ hasPasted: false, differentRows: 2 })).toBe(false)
    expect(needsChoice({ hasPasted: true, differentRows: 0 })).toBe(false)
    expect(needsChoice({ hasPasted: true, differentRows: 1 })).toBe(true)
  })

  it('formata quantidade com até 4 casas e a diferença com sinal', () => {
    expect(formatCaseQuantity(2000)).toBe('2.000')
    expect(formatCaseQuantity(1.2346)).toBe('1,2346')
    expect(formatCaseQuantity(null)).toBe('—')
    expect(formatDifference(0.0001)).toBe('+0,0001')
    expect(formatDifference(-2)).toBe('-2')
    expect(formatDifference(0)).toBe('0')
  })

  it('lê a lista de casos que falharam da resposta da liberação', () => {
    expect(failingCases({ testCases: ['A: diferente'] })).toEqual(['A: diferente'])
    expect(failingCases(undefined)).toEqual([])
  })
})
