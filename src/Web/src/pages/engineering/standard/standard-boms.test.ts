import { describe, expect, it } from 'vitest'
import { fromStandard, perUnitQty, standardDraft, standardPath, standardSituation } from './standard-boms'

describe('estrutura padrão (ENG-03)', () => {
  it('situação na lista: liberada, liberada com rascunho e só rascunho', () => {
    expect(standardSituation({ releasedRevision: 2, draftRevision: null })).toEqual({ label: 'Liberada rev. 2', tone: 'ok' })
    expect(standardSituation({ releasedRevision: 0, draftRevision: 1 }).label).toBe('Liberada rev. 0 · rascunho da rev. 1')
    expect(standardSituation({ releasedRevision: null, draftRevision: 0 })).toEqual({ label: 'Rascunho rev. 0', tone: 'info' })
  })

  it('linha da estrutura vira linha do editor sem saldo e com a unidade de estoque quando não há conversão', () => {
    const draft = standardDraft({
      id: 'l1', sequence: 1, itemId: 'i1', itemCode: 'MP-1', itemName: 'Chapa', itemType: 'RawMaterial', itemActive: true, quantity: 2, unitId: 'kg', unitCode: 'KG',
      scrapPct: 5, notes: null, quantityPerUnit: 2.1, stockUnitId: 'kg', stockUnitCode: 'KG', units: [],
    })
    expect(draft).toMatchObject({ quantity: '2.0000', scrapPct: '5.00', notes: '', available: null })
    expect(draft.units).toEqual([{ unitId: 'kg', code: 'KG', isStockUnit: true, toStock: 1 }])
  })

  it('textos de origem e caminho', () => {
    expect(fromStandard(3)).toBe('Da estrutura padrão, rev. 3')
    expect(standardPath('abc')).toBe('/app/engenharia/estruturas/abc')
  })
})

describe('quantidade por unidade em 6 casas (ENG-03, revisão)', () => {
  it('mostra até 6 casas sem zeros à direita', () => {
    expect(perUnitQty(0.000025, 'KG')).toBe('0,000025 KG')
    expect(perUnitQty(2.1)).toBe('2,1')
    expect(perUnitQty(null)).toBe('—')
  })
})
