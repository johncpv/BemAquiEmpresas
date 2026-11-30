import type { ContractResultView, ResultRevenue } from '@/api/generated/model'

/** Dicas da aba Resultado do contrato (EXE-07): os termos que confundem, na mesma régua da ajuda. */
export const RESULT_DICAS = {
  contratada: 'Marcos: o valor vigente do contrato (original mais aditivos aprovados). Assinatura: as mensalidades, multas e diferenças já emitidas (cortesia não tem título).',
  faturada: 'Títulos emitidos (fora os previstos, que ainda esperam o evento, e os cancelados). Não é a nota fiscal. O marco recebido antes da implantação conta como faturado e recebido.',
  recebida: 'Soma das baixas dos títulos do contrato e da assinatura.',
  margemPrevista: 'Receita contratada menos o custo orçado do projeto. Sem orçamento de custo, fica em branco (não é 100%).',
  margemAtual: 'Receita contratada menos o custo projetado: o que já foi gasto mais o que ainda falta pelo orçado ou pelo comprometido.',
  mrr: 'Receita recorrente mensal do contrato neste mês, pelo mesmo cálculo do painel Receita recorrente.',
} as const

export interface ResultRow {
  key: 'milestones' | 'subscription' | 'total'
  label: string
  revenue: ResultRevenue
}

/**
 * Linhas da tabela por origem: Marcos sempre; Assinatura só no contrato com assinatura ou com título dela; Total quando há as duas. Sem subscriptions.view a
 * API manda `subscriptionRevenue` nulo: a linha Assinatura some e o Total (que soma tudo) fica.
 */
export function resultRows(view: Pick<ContractResultView, 'milestones' | 'subscriptionRevenue' | 'total' | 'subscriptions'>): ResultRow[] {
  const sub = view.subscriptionRevenue
  const withSubscription = view.subscriptions > 0 || (!!sub && (sub.contracted !== 0 || sub.billed !== 0))
  return [
    { key: 'milestones', label: 'Marcos', revenue: view.milestones },
    ...(withSubscription && sub ? [{ key: 'subscription' as const, label: 'Assinatura', revenue: sub }] : []),
    ...(withSubscription ? [{ key: 'total' as const, label: 'Total', revenue: view.total }] : []),
  ]
}

/** Margem atual abaixo da prevista (desvio negativo): o alerta leva aos custos do projeto. Prejuízo (atual < 0) é crítico. */
export function marginAlert(view: Pick<ContractResultView, 'cost'>): 'crit' | 'warn' | null {
  const m = view.cost?.margin
  if (!m) return null
  if (m.current < 0) return 'crit'
  return m.deviationPp !== null && m.deviationPp !== undefined && m.deviationPp < 0 ? 'warn' : null
}
