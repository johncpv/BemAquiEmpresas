import { describe, expect, it } from 'vitest'
import { formatPoints, impactOf, toneOf } from './price-suggestion'

describe('formação de preço no produto (CAT-08)', () => {
  it('prévia: preço e margem antes e depois', () => {
    const impact = impactOf({ currentPrice: 120, suggestedPrice: 200, currentMarginPct: 6.6667, suggestedMarginPct: 40, marginTone: 'Crit' })
    expect(impact).toEqual({ from: 120, to: 200, priceDelta: 80, marginFrom: 6.6667, marginTo: 40, marginDelta: 33.33 })
  })

  it('sem preço na tabela: só o sugerido, sem diferença', () => {
    const impact = impactOf({ currentPrice: null, suggestedPrice: 50, currentMarginPct: null, suggestedMarginPct: 40, marginTone: 'None' })
    expect(impact).toMatchObject({ from: null, to: 50, priceDelta: null, marginDelta: null })
  })

  it('sem sugerido ou já no sugerido: nada a aplicar', () => {
    expect(impactOf({ currentPrice: 10, suggestedPrice: null, marginTone: 'None' })).toBeNull()
    expect(impactOf({ currentPrice: 200, suggestedPrice: 200, marginTone: 'Ok' })).toBeNull()
  })

  it('tom do chip pela regra do servidor', () => {
    expect(toneOf({ marginTone: 'Crit' })).toBe('crit')
    expect(toneOf({ marginTone: 'Warn' })).toBe('warn')
    expect(toneOf({ marginTone: 'Ok' })).toBe('ok')
    expect(toneOf({ marginTone: 'None' })).toBe('neutral')
  })

  it('pontos percentuais com sinal', () => {
    expect(formatPoints(33.33)).toBe('+33,33 p.p.')
    expect(formatPoints(-1.5)).toBe('−1,5 p.p.')
    expect(formatPoints(0)).toBe('0 p.p.')
  })
})
