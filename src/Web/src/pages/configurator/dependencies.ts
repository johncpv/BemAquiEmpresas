import type { RuleInsights, UsageRef, VariableDoc } from '@/api/generated/model'

/** Um nó da árvore de dependências: o elemento, os que vêm abaixo dele e, se o caminho voltou a um elemento já visitado, `cycle`. */
export interface DependencyNode {
  ref: UsageRef
  children: DependencyNode[]
  cycle?: boolean
}

const MAX_DEPTH = 12
const MAX_NODES = 400

export const REF_KIND_LABEL: Record<string, string> = {
  question: 'Pergunta', constant: 'Constante técnica', table: 'Tabela', variable: 'Cálculo', product: 'Regra do Produto', line: 'Regra de material', check: 'Verificação',
}

function walk(insights: Pick<RuleInsights, 'usage'>, id: string, side: 'usedBy' | 'uses', path: ReadonlySet<string>, budget: { left: number }, depth: number): DependencyNode[] {
  const usage = insights.usage.find((u) => u.id === id)
  const out: DependencyNode[] = []
  for (const ref of usage?.[side] ?? []) {
    if (budget.left <= 0) break
    budget.left--
    if (path.has(ref.id)) {
      out.push({ ref, children: [], cycle: true })
      continue
    }
    // Só o cálculo leva adiante: regra de material, verificação e produto são o fim da linha; pergunta, constante e tabela não usam nada.
    const goes = ref.kind === 'variable' && depth < MAX_DEPTH
    out.push({ ref, children: goes ? walk(insights, ref.id, side, new Set([...path, ref.id]), budget, depth + 1) : [] })
  }
  return out
}

/** "Usado em": tudo o que depende do valor, direto e indireto (cálculo que usa cálculo, regra de material, verificação). Cálculos em círculo não travam: o retorno vem marcado. */
export const usedByTree = (insights: Pick<RuleInsights, 'usage'>, id: string): DependencyNode[] => walk(insights, id, 'usedBy', new Set([id]), { left: MAX_NODES }, 0)

/** "Depende de": o que o cálculo usa, direto e indireto (só cálculo tem "usa"; os outros elementos ficam sem filhos). */
export const dependsOnTree = (insights: Pick<RuleInsights, 'usage'>, id: string): DependencyNode[] => walk(insights, id, 'uses', new Set([id]), { left: MAX_NODES }, 0)

export function countNodes(nodes: readonly DependencyNode[]): number {
  return nodes.reduce((n, node) => n + 1 + countNodes(node.children), 0)
}

/** Cálculo com o nível dele na ordem em que o motor calcula (0 não usa outro cálculo). */
export interface OrderedCalculation {
  variable: VariableDoc
  level: number
}

/** Os cálculos na ordem de cálculo do servidor (`insights.order`); o que ainda não foi gravado (sem id) vai ao fim, no nível 0. */
export function calculationOrder(variables: readonly VariableDoc[], insights: Pick<RuleInsights, 'order'>): OrderedCalculation[] {
  const levels = new Map((insights.order ?? []).map((o, position) => [o.id, { level: o.level, position }]))
  const known = variables.filter((v) => v.id && levels.has(v.id)).sort((a, b) => levels.get(a.id!)!.position - levels.get(b.id!)!.position)
  const unknown = variables.filter((v) => !v.id || !levels.has(v.id))
  return [...known.map((variable) => ({ variable, level: levels.get(variable.id!)!.level })), ...unknown.map((variable) => ({ variable, level: 0 }))]
}
