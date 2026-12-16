/** Regras de tela de "Publicar vários" (MKT-06g): passos, textos, dicas e a seleção. Sem chamada de API aqui. */

export const BATCH_STEPS = ['Escolher produtos', 'Revisar', 'Publicar', 'Resultado'] as const
export type BatchStep = 0 | 1 | 2 | 3

export const BATCH_DICAS = {
  sugerida: 'O canal sugeriu esta categoria pelo título. A ficha só fica pronta depois que você confere: aceite a sugestão ou escolha outra.',
  lembrada: 'A categoria veio da memória da conta: é a que você já usou para produtos desta categoria do sistema.',
  tetoPorDia: 'O máximo de anúncios publicados nesta conta em 24 horas, somando o que foi pelo lote e o que foi um a um. O que passar fica para o próximo dia.',
  retido: 'O lote passou do limite de lote da conta. Ele fica parado em "Retidos" até alguém com Aprovar conferir a prévia e aprovar. Quem pediu não aprova o próprio lote.',
} as const

export const EMPTY_SELECTION_TITLE = 'Nenhum produto com esses filtros'
export const BATCH_ERROR_MESSAGE = 'Tente de novo. Se continuar, veja a Saúde da integração.'
export const NEXT_PUBLISHED = 'Ver os anúncios publicados'
export const NEXT_FIX = 'Corrigir os reprovados'

/** "Criar fichas de 120 produtos". */
export function createLabel(count: number): string {
  if (count <= 0) return 'Marque os produtos'
  return `Criar fichas de ${count} ${count === 1 ? 'produto' : 'produtos'}`
}

/** "Criando fichas: 80 de 120". */
export function progressLabel(processed: number, total: number): string {
  return `Criando fichas: ${Math.min(processed, total)} de ${total}`
}

/** O passo da tela pelo lote: sem lote, escolher; criando, revisar (com o andamento); com envio, publicar; tudo terminado, resultado. */
export function stepOf(batch: { state: string; rows: { tab: string }[] } | undefined): BatchStep {
  if (!batch) return 0
  if (batch.state === 'Creating') return 1
  const rows = batch.rows
  if (rows.length > 0 && rows.every((r) => r.tab === 'Published' || r.tab === 'Failed')) return 3
  if (rows.some((r) => r.tab === 'Sending' || r.tab === 'Published' || r.tab === 'Failed')) return 2
  return 1
}

/** Marca ou desmarca um id. */
export function toggle(selected: string[], id: string): string[] {
  return selected.includes(id) ? selected.filter((s) => s !== id) : [...selected, id]
}

/** Todos os que podem entrar, até o teto do lote; o que já estava marcado e saiu dos elegíveis cai fora. */
export function selectAll(candidates: { productId: string; reason?: string | null }[], max: number): string[] {
  return candidates.filter((c) => !c.reason).slice(0, max).map((c) => c.productId)
}

/** Ficam só as linhas da aba (ou todas, sem aba). */
export function rowsOfTab<T extends { tab: string }>(rows: T[], tab: string | null): T[] {
  return tab ? rows.filter((r) => r.tab === tab) : rows
}

/** "Sobra 12,5%" com uma casa; sem custo, nada. */
export function leftoverLabel(percent: number | null | undefined): string | null {
  if (percent == null) return null
  return `${percent.toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}%`
}

/** Tom do chip de categoria: sugerida pede conferência (alerta), lembrada é informativa. */
export function categoryChipTone(chip: string | null | undefined): 'warn' | 'info' | 'neutral' {
  if (chip === 'Sugerida: confira') return 'warn'
  if (chip === 'Lembrada') return 'info'
  return 'neutral'
}

/** A situação de um envio do lote no histórico. */
export function sendStateLabel(state: string): string {
  switch (state) {
    case 'Held': return 'Retido'
    case 'Approved': return 'Aprovado'
    case 'Refused': return 'Descartado'
    case 'Expired': return 'Expirado'
    default: return 'Enviado'
  }
}
