import type { RenameRequest } from '@/api/generated/model'

/** O que a troca de chave precisa saber de cada valor: o id estável e a chave que ele tem na tela. */
interface Keyed {
  id?: string | null
  key?: string | null
}

interface Draftish {
  questions: readonly Keyed[]
  constants: readonly Keyed[]
  variables: readonly Keyed[]
}

/**
 * As chaves que a pessoa trocou entre o rascunho gravado e o da tela (CFG-02d CA 9): valor pelo id estável (pergunta, constante técnica e cálculo) cuja chave
 * mudou para uma não vazia. Valor novo (sem id) não conta: não há fórmula que o use ainda.
 */
export function renamesOf(base: Draftish, draft: Draftish): RenameRequest[] {
  const before = new Map<string, string>()
  for (const item of [...base.questions, ...base.constants, ...base.variables]) if (item.id) before.set(item.id, item.key ?? '')
  const out: RenameRequest[] = []
  for (const item of [...draft.questions, ...draft.constants, ...draft.variables]) {
    const was = item.id ? before.get(item.id) : undefined
    if (item.id && was !== undefined && was !== '' && (item.key ?? '') !== '' && was !== item.key) out.push({ id: item.id, newKey: item.key! })
  }
  return out
}
