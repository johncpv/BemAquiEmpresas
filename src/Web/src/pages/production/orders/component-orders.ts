/** Linha da prévia "Gerar OS dos conjuntos" como o diálogo usa (CFG-05b B-1). */
export interface CandidateLike {
  bomLineId: string
  itemId: string
  suggested: number
  maxQuantity: number
  existingOrders: { status: string }[]
}

/** Textos das dicas da OS do conjunto (CFG-05b B-12). */
export const COMPONENT_DICAS = {
  conjunto: 'OS que fabrica um conjunto (cabine, porta, quadro) que entra na BOM de outra OS, a OS de origem. O custo dela chega ao projeto quando o conjunto é baixado na OS de origem.',
  sugerida: 'O que falta: a necessidade da OS menos o reservado, o baixado e o disponível no estoque, menos o que já está em OS do conjunto aberta.',
  limite: 'Você pode gerar até a necessidade da OS mais 20%. Acima disso, revise a BOM da OS de origem.',
  precedencia: 'A OS de origem só entra no plano depois do fim previsto das OS dos conjuntos dela.',
} as const

const number = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 })

export const qty = (value: number) => number.format(value)

/**
 * Quantidades iniciais do diálogo: a sugerida de cada linha; com `itemId` (vindo de "Fabricados em falta", B-7), só a linha do item escolhido vem
 * marcada.
 */
export function initialQuantities(lines: CandidateLike[], itemId?: string): Record<string, string> {
  const result: Record<string, string> = {}
  for (const l of lines) {
    const picked = (!itemId || l.itemId === itemId) && l.suggested > 0
    result[l.bomLineId] = picked ? String(l.suggested) : ''
  }
  return result
}

/** Converte "1,5" e "1.5" em número; vazio ou inválido vira 0. */
export function parseQuantity(text: string): number {
  const n = Number(text.trim().replace(',', '.'))
  return Number.isFinite(n) && n > 0 ? n : 0
}

/** Linhas a gerar (só as com quantidade) e o problema de cada uma acima do limite (B-11, o mesmo texto do servidor). */
export function selection<T extends CandidateLike>(lines: T[], quantities: Record<string, string>) {
  const chosen = lines.map((l) => ({ line: l, quantity: parseQuantity(quantities[l.bomLineId] ?? '') })).filter((c) => c.quantity > 0)
  const over = chosen.filter((c) => c.quantity > c.line.maxQuantity)
  return { chosen, over }
}

/** Verbo do botão (B-2): "Gerar 1 OS", "Gerar 3 OS". */
export const generateVerb = (count: number) => `Gerar ${count} OS`

/** "Conjunto da OS-2026-0001" (lista, Kanban, detalhe). */
export const parentLabel = (parentNumber: string) => `Conjunto da ${parentNumber}`

/** Situação aberta (B-6: a lista de OS dos conjuntos abertas quando a origem é cancelada). */
export const isOpenOrder = (status: string) => status !== 'Completed' && status !== 'Cancelled'
