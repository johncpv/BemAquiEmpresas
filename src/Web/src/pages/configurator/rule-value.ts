import type { RuleIssueDoc, RuleKindDescription } from '@/api/generated/model'
import { type Params, defaultParams } from './rules'

/** O que uma regra guarda na tela: o tipo escolhido, a versão em que nasceu e os campos (CFG-02a CA 1). */
export interface RuleValue {
  ruleKind: string
  ruleKindVersion?: number | null
  ruleParams: Params
}

export const emptyRule = (kind: RuleKindDescription | undefined): RuleValue => ({ ruleKind: kind?.kind ?? '', ruleKindVersion: null, ruleParams: kind ? defaultParams(kind.fields) : {} })

/** Erros do 422 de uma regra: do caminho `ruleParams.x` ficam só os campos (`x`). */
export function ruleErrors(fields: Record<string, string[]>, prefix: string): Record<string, string> {
  const out: Record<string, string> = {}
  for (const [path, messages] of Object.entries(fields)) {
    if (path.startsWith(`${prefix}.ruleParams.`)) out[path.slice(prefix.length + '.ruleParams.'.length)] = messages.join(' ')
    else if (path === `${prefix}.ruleKind` || path === `${prefix}.ruleParams`) out[''] = messages.join(' ')
  }
  return out
}

export const issueText = (issues?: readonly RuleIssueDoc[] | null) => (issues ?? []).map((i) => i.message).join(' ')

/** "Trocar para fórmula livre" já com o texto gerado (CA 24): o campo abre preenchido com a fórmula final do servidor. */
export const toFree = (formula: string | null | undefined): RuleValue => ({ ruleKind: 'Free', ruleKindVersion: null, ruleParams: { formula: formula ?? '' } })
