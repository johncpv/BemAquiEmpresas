import { describe, expect, it } from 'vitest'
import type { DreCompareRow } from '@/api/generated/model'
import { centersSummary, NONE, parseCenters, serializeCenters } from './cost-center-filter'
import { toCompareTree } from './dre/dre'

describe('Filtro por centro de custo (FIN-11)', () => {
  it('lê e grava o filtro da URL sem vazios nem repetidos', () => {
    expect(parseCenters(undefined)).toEqual([])
    expect(parseCenters('a, none,,a')).toEqual(['a', NONE])
    expect(serializeCenters([])).toBeUndefined()
    expect(serializeCenters(['a', NONE])).toBe('a,none')
  })

  it('resume o filtro: todos, o nome do centro, "Sem centro de custo" ou a quantidade', () => {
    const names = new Map([['a', '1 Obras']])
    expect(centersSummary([], names)).toBe('Todos os centros')
    expect(centersSummary(['a'], names)).toBe('1 Obras')
    expect(centersSummary([NONE], names)).toBe('Sem centro de custo')
    expect(centersSummary(['a', NONE], names)).toBe('2 centros')
  })

  it('monta a árvore da comparação pelas chaves do DRE', () => {
    const row = (key: string, kind: DreCompareRow['kind'], parentKey: string | null = null, extra: Partial<DreCompareRow> = {}): DreCompareRow => ({
      key, kind, label: key, group: null, accountId: null, code: null, parentKey, level: 1, values: [1, 2], total: 3, criticalWhenNegative: false, hasChildren: false, ...extra,
    })
    const tree = toCompareTree([row('group:GrossRevenue', 'Group'), row('account:1', 'Account', 'group:GrossRevenue', { code: '1.1', label: 'Vendas' }), row('subtotal:NetRevenue', 'Subtotal')])
    expect(tree.map((n) => n.id)).toEqual(['group:GrossRevenue', 'subtotal:NetRevenue'])
    expect(tree[0].children?.[0].label).toBe('1.1 Vendas')
  })
})
