import { describe, expect, it } from 'vitest'
import type { CostSheetLineView, CostSheetView } from '@/api/generated/model'
import { emptyLine, overridesOf, rowsOf, sectionOffsets, sheetInputOf, sourceLabel, standardLinesOf } from './cost-sheet'

const line = (patch: Partial<CostSheetLineView>): CostSheetLineView => ({
  costType: 'Material', description: null, itemId: null, itemCode: null, itemName: null, unitCode: null, self: false, workCenterId: null, workCenterName: null,
  positionId: null, positionName: null, partyId: null, partyName: null, quantity: 1, fixedUnitCost: null, fixedAt: null, unitCost: null, total: null,
  source: 'None', sourceRevision: null, ...patch,
})

const view = (lines: CostSheetLineView[], patch: Partial<CostSheetView> = {}) => ({
  itemId: 'i1', itemCode: 'P1', itemName: 'Peça', unitCode: 'UN', itemType: 'Finished', saved: true, id: 's1', revision: 1, updatedAt: null, version: 7,
  costBasis: null, pct: null, taxPct: 2, commissionPct: null, expensesPct: null, minMarginPct: null, minPrice: 150,
  inherited: { costBasis: 'AverageCost', pct: 40, taxPct: 6, commissionPct: 3, expensesPct: 1, minMarginPct: 15, categoryRuleName: null },
  effective: { mode: 'Margin', defaultPct: 40, taxPct: 2, commissionPct: 3, expensesPct: 1, rounding: 'Cent', minMarginPct: 15, costBasis: 'AverageCost', variablePct: 6 },
  lines, missingCostLines: 0, result: { referenceCost: null, suggestedPrice: null, minimumPrice: 150, marginPct: null, variablePct: 6 }, ...patch,
}) as CostSheetView

describe('ficha de custo (PRC-02)', () => {
  it('agrupa por natureza e devolve na ordem das seções, com o custo fixado só no material e na mão de obra', () => {
    const v = view([
      line({ costType: 'Freight', unitCost: 4, source: 'Value' }),
      line({ costType: 'Material', itemId: 'i1', self: true, unitCode: 'UN', unitCost: 10, source: 'AverageCost' }),
      line({ costType: 'Labor', positionId: 'p1', quantity: 1.5, fixedUnitCost: 60, unitCost: 60, source: 'Fixed' }),
    ])
    const rows = rowsOf(v)
    expect(rows.Material[0].item?.label).toBe('O próprio item')
    expect(rows.Material[0].unitCost).toBeNull()
    expect(rows.Labor[0].unitCost).toBe('60')
    expect(rows.Freight[0].unitCost).toBe('4')
    const input = sheetInputOf(rows, overridesOf(v), v.version)
    expect(input.lines.map((l) => l.costType)).toEqual(['Material', 'Labor', 'Freight'])
    expect(input.lines[2]).toMatchObject({ quantity: 1, unitCost: 4, itemId: null })
    expect(input).toMatchObject({ taxPct: 2, pct: null, costBasis: null, minPrice: 150, version: 7 })
    expect(sectionOffsets(rows)).toMatchObject({ Material: 0, Labor: 1, Installation: 2, Freight: 2, Tax: 3, Other: 3 })
  })

  it('linhas da estrutura padrão (ENG-03) ficam fora do editor e o envio leva só a escolha', () => {
    const v = view([
      line({ costType: 'Freight', unitCost: 4, source: 'Value' }),
      line({ costType: 'Material', itemId: 'c1', itemCode: 'MP', itemName: 'Chapa', quantity: 2.1, unitCost: 50, total: 105, source: 'AverageCost', standardBomRevision: 3 }),
    ], { useStandardBom: true, standardBom: { id: 'sb', revision: 3, releasedAt: '2026-11-29T00:00:00Z', lineCount: 1 } })
    const rows = rowsOf(v)
    expect(rows.Material).toHaveLength(0)
    expect(standardLinesOf(v)).toHaveLength(1)
    const input = sheetInputOf(rows, overridesOf(v), v.version)
    expect(input.lines.map((l) => l.costType)).toEqual(['Freight'])
    expect(input.useStandardBom).toBe(true)
  })

  it('linha nova nasce com quantidade 1 e custo vivo', () => {
    expect(emptyLine()).toMatchObject({ quantity: '1', unitCost: null, item: null })
  })

  it('explica a origem do custo e a falta dele', () => {
    expect(sourceLabel({ source: 'AverageCost', unitCost: 10 })).toBe('Custo médio')
    expect(sourceLabel({ source: 'AverageCost', unitCost: null })).toBe('Sem custo médio')
    expect(sourceLabel({ source: 'Sheet', unitCost: 13, sourceRevision: 2 })).toBe('Ficha do item, versão 2')
    expect(sourceLabel({ source: 'HourlyCost', unitCost: null })).toBe('Cargo sem custo-hora')
    expect(sourceLabel({ source: 'Fixed', unitCost: 1, fixedAt: '2026-11-28T15:00:00Z' })).toBe('Fixado em 28/11/2026')
  })
})
