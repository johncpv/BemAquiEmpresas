import { describe, expect, it } from 'vitest'
import type { PriceReviewView } from '@/api/generated/model'
import { applyItemsOf, changePct, doneText, previewOf, reasonOf } from './price-reviews'

const row = (over: Partial<PriceReviewView>): PriceReviewView => ({
  id: 'r1', itemId: 'i1', itemCode: 'A1', itemName: 'Item', reason: 'BelowTarget', productId: 'p1', priceListName: 'Balcão', listPrice: 200,
  previousSuggestedPrice: 200, suggestedPrice: 300, minimumPrice: 200, referenceCost: 150, marginAtListPrice: 15, marginAtSuggestedPrice: 40,
  canApply: true, openedAt: '2026-11-30T12:00:00Z', updatedAt: '2026-11-30T12:00:00Z', ...over,
})

describe('Preços a revisar (PRC-05)', () => {
  it('motivo com o tom do chip, do mais grave ao menos grave', () => {
    expect(reasonOf('BelowMinimum')).toMatchObject({ label: 'Abaixo do mínimo', tone: 'crit' })
    expect(reasonOf('BelowTarget').tone).toBe('warn')
    expect(reasonOf('SuggestedChanged').tone).toBe('info')
  })

  it('variação do sugerido em %', () => {
    expect(changePct(200, 300)).toBe(50)
    expect(changePct(200, 189)).toBe(-5.5)
    expect(changePct(null, 300)).toBeNull()
  })

  it('a prévia do lote ignora o item sem produto e mostra a pior margem antes e depois', () => {
    const preview = previewOf([row({}), row({ id: 'r2', listPrice: 100, suggestedPrice: 120, marginAtListPrice: 5, marginAtSuggestedPrice: 38 }), row({ id: 'r3', canApply: false, listPrice: null })])
    expect(preview).toEqual({ count: 2, currentTotal: 300, suggestedTotal: 420, worstMarginBefore: 5, worstMarginAfter: 38 })
  })

  it('o corpo do Aplicar leva o sugerido e o preço que a pessoa viu', () => {
    expect(applyItemsOf([row({}), row({ id: 'r3', canApply: false })])).toEqual([{ reviewId: 'r1', expectedSuggestedPrice: 300, expectedListPrice: 200 }])
  })

  it('confirmação com o mesmo verbo', () => {
    expect(doneText('apply', 3)).toBe('3 preços aplicados na tabela.')
    expect(doneText('keep', 1)).toBe('1 preço mantido.')
  })
})
