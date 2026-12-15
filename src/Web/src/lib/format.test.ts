import { describe, expect, it } from 'vitest'
import { formatDate } from './format'

describe('formatDate', () => {
  it('data de negócio não muda de dia', () => {
    expect(formatDate('2026-11-29')).toBe('29/11/2026')
  })

  it('instante com hora mostra o dia em Brasília em vez de quebrar a tela', () => {
    expect(formatDate('2026-11-29T18:40:00.123Z')).toBe('29/11/2026')
    expect(formatDate('2026-11-30T01:00:00Z')).toBe('29/11/2026')
  })

  it('valor vazio ou inválido não quebra a tela', () => {
    expect(formatDate('')).toBe('')
    expect(formatDate('abc')).toBe('')
  })
})
