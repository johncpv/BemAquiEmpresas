import { createContext, useContext } from 'react'
import type { AnalysisView, FormulaFunctionDoc, TableDoc } from '@/api/generated/model'
import type { ComboOption } from '@/components/form/combobox'
import type { ScopeOption } from './rules'

/** O que o editor da fórmula livre precisa do servidor (CFG-02d): a lista de funções do motor e a análise do texto em edição. */
export interface FormulaServices {
  functions: readonly FormulaFunctionDoc[]
  /** Confere o texto sobre a revisão gravada (sem calcular). `expected` é o tipo que o lugar exige; `variableId`, o cálculo que está sendo editado. */
  analyze: (formula: string, expected: string | undefined, variableId: string | undefined) => Promise<AnalysisView>
}

/** O que um formulário de regra precisa do configurador aberto: valores que ela pode usar, tabelas, itens e a criação no lugar (CFG-02a CA 21 e 22). */
export interface RuleContextValue {
  scope: readonly ScopeOption[]
  tables: readonly TableDoc[]
  searchItems: (term: string) => Promise<ComboOption[]>
  itemLabel: (id: string) => string | undefined
  /** "+ Criar…": abre o formulário curto por cima; devolve o valor criado, já com id, ou nada se a pessoa desistiu. */
  create: (kind: ScopeOption['kind']) => Promise<ScopeOption | null>
  readOnly: boolean
  /** Sem isto (telas que só mostram a regra), a fórmula livre é um campo de texto simples. */
  formulas?: FormulaServices
}

const RuleCtx = createContext<RuleContextValue | null>(null)
export const RuleProvider = RuleCtx.Provider
export function useRuleContext(): RuleContextValue {
  const ctx = useContext(RuleCtx)
  if (!ctx) throw new Error('RuleProvider ausente')
  return ctx
}
