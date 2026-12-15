import { describe, expect, it } from 'vitest'
import type { RuleInsights, UsageRef, ValueUsage, VariableDoc } from '@/api/generated/model'
import { calculationOrder, countNodes, dependsOnTree, usedByTree } from './dependencies'

const ref = (kind: string, id: string, label = id): UsageRef => ({ kind, id, label })
const usage = (id: string, uses: UsageRef[], usedBy: UsageRef[]): ValueUsage => ({ id, uses, usedBy })

// largura -> area -> painel -> regra de material -> (fim); painel também alimenta a verificação.
const insights: Pick<RuleInsights, 'usage' | 'order'> = {
  usage: [
    usage('largura', [], [ref('variable', 'area', 'Área')]),
    usage('area', [ref('question', 'largura', 'Largura')], [ref('variable', 'painel', 'Painel')]),
    usage('painel', [ref('variable', 'area', 'Área')], [ref('line', 'l1', 'Perfil'), ref('check', 'k1', 'Painel grande')]),
    usage('tabela', [], [ref('variable', 'painel', 'Painel')]),
  ],
  order: [{ id: 'area', level: 0 }, { id: 'painel', level: 1 }],
}

describe('árvore de dependências', () => {
  it('"Usado em" segue o cálculo que usa o cálculo até a regra de material e a verificação', () => {
    const tree = usedByTree(insights, 'largura')

    expect(tree.map((n) => n.ref.label)).toEqual(['Área'])
    expect(tree[0].children.map((n) => n.ref.label)).toEqual(['Painel'])
    expect(tree[0].children[0].children.map((n) => [n.ref.kind, n.ref.label])).toEqual([['line', 'Perfil'], ['check', 'Painel grande']])
    expect(countNodes(tree)).toBe(4)
  })

  it('"Depende de" sobe pelo que o cálculo usa, direto e indireto', () => {
    const tree = dependsOnTree(insights, 'painel')

    expect(tree.map((n) => n.ref.label)).toEqual(['Área'])
    expect(tree[0].children.map((n) => n.ref.label)).toEqual(['Largura'])
  })

  it('tabela e pergunta sem uso dão árvore vazia', () => {
    expect(usedByTree(insights, 'nao-existe')).toEqual([])
    expect(dependsOnTree(insights, 'largura')).toEqual([])
  })

  it('cálculos em círculo não travam: o retorno vem marcado', () => {
    const loop: Pick<RuleInsights, 'usage'> = {
      usage: [usage('a', [ref('variable', 'b')], [ref('variable', 'b')]), usage('b', [ref('variable', 'a')], [ref('variable', 'a')])],
    }

    const tree = usedByTree(loop, 'a')

    expect(tree[0].ref.id).toBe('b')
    expect(tree[0].children[0]).toMatchObject({ ref: { id: 'a' }, cycle: true, children: [] })
  })
})

describe('ordem de cálculo', () => {
  const variable = (id: string | null, label: string): VariableDoc => ({ id, key: label, label })

  it('usa a ordem e o nível do servidor e deixa o que ainda não foi gravado no fim', () => {
    const list = [variable('painel', 'painel'), variable(null, 'novo'), variable('area', 'area')]

    const ordered = calculationOrder(list, insights)

    expect(ordered.map((o) => [o.variable.label, o.level])).toEqual([['area', 0], ['painel', 1], ['novo', 0]])
  })

  it('sem ordem do servidor mantém a lista', () => {
    const list = [variable('a', 'a'), variable('b', 'b')]

    expect(calculationOrder(list, {}).map((o) => o.variable.label)).toEqual(['a', 'b'])
  })
})
