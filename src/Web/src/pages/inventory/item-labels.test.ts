import { describe, expect, it } from 'vitest'
import { barcodeSummary } from './item-labels'

describe('código de barras do item na lista e no cadastro (PDV-17)', () => {
  it('mostra o da unidade e quantos mais há; sem código, nada', () => {
    expect(barcodeSummary('7891000100103', 1)).toBe('7891000100103')
    expect(barcodeSummary('7891000100103', 3)).toBe('7891000100103 e mais 2')
    expect(barcodeSummary(null, 0)).toBeNull()
    expect(barcodeSummary(undefined, undefined)).toBeNull()
  })
})
