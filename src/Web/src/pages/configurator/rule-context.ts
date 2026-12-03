import { createContext, useContext } from 'react'
import type { TableDoc } from '@/api/generated/model'
import type { ComboOption } from '@/components/form/combobox'
import type { ScopeOption } from './rules'

/** O que um formulário de regra precisa do configurador aberto: valores que ela pode usar, tabelas, itens e a criação no lugar (CFG-02a CA 21 e 22). */
export interface RuleContextValue {
  scope: readonly ScopeOption[]
  tables: readonly TableDoc[]
  searchItems: (term: string) => Promise<ComboOption[]>
  itemLabel: (id: string) => string | undefined
  /** "+ Criar…": abre o formulário curto por cima; devolve o valor criado, já com id, ou nada se a pessoa desistiu. */
  create: (kind: ScopeOption['kind']) => Promise<ScopeOption | null>
  readOnly: boolean
}

const RuleCtx = createContext<RuleContextValue | null>(null)
export const RuleProvider = RuleCtx.Provider
export function useRuleContext(): RuleContextValue {
  const ctx = useContext(RuleCtx)
  if (!ctx) throw new Error('RuleProvider ausente')
  return ctx
}

