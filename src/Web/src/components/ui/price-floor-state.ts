/** Situação do preço abaixo do mínimo no documento (PRC-04), como o servidor devolve no orçamento e no pedido. */
export interface PriceFloorInfo {
  belowCount: number
  requestedByYou: boolean
  requestedBy?: string | null
  requestedAt?: string | null
  approvedBy?: string | null
  approvedAt?: string | null
  selfApproved: boolean
}

export const PRICE_FLOOR_DICA =
  'O mínimo vem da Precificação (margem mínima da política, da categoria ou do item, ou o mínimo fixo da ficha). Abaixo dele, o documento só segue com a aprovação de outra pessoa que aprova.'

export type PriceFloorAction = 'request' | 'approve' | null

/**
 * O que a faixa mostra (CA 4, 7 e 8): aprovado (quem e se foi "Autoaprovado"), aguardando (quem pediu) ou abaixo sem pedido; e a ação certa para o
 * papel: quem aprova e não pediu, "Aprovar preço"; quem edita, "Pedir aprovação" (uma vez); quem pediu e aprova, nada (outra pessoa aprova).
 */
export function priceFloorState(floor: PriceFloorInfo, can: { edit: boolean; approve: boolean }): { text: string; action: PriceFloorAction; tone: 'ok' | 'warn' } {
  const n = floor.belowCount
  const items = n === 1 ? '1 item abaixo do preço mínimo' : `${n} itens abaixo do preço mínimo`
  if (floor.approvedBy) {
    return { tone: 'ok', action: null, text: `${items}: preço aprovado por ${floor.approvedBy}${floor.selfApproved ? ' (Autoaprovado: não há outro aprovador)' : ''}.` }
  }
  if (can.approve && !floor.requestedByYou) {
    return { tone: 'warn', action: 'approve', text: `${items}${floor.requestedBy ? `, pedido por ${floor.requestedBy}` : ''}. Confira e aprove o preço para o documento seguir.` }
  }
  if (floor.requestedAt) {
    return { tone: 'warn', action: null, text: `${items}. Aprovação pedida${floor.requestedBy ? ` por ${floor.requestedBy}` : ''}: quem aprova foi avisado. Você pode continuar editando.` }
  }
  return {
    tone: 'warn', action: can.edit ? 'request' : null,
    text: `${items}. Para seguir, outra pessoa que aprova precisa aprovar o preço${can.approve ? ' (você pediu este preço)' : ''}.`,
  }
}

/**
 * Texto da dica do chip (CA 4). Revisão M2: o valor do mínimo só chega a quem vê a Precificação ou o custo; para os demais, a dica não mostra número.
 */
export function belowMinimumDica(minimum?: number | null): string {
  const value = minimum != null ? `Mínimo ${new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' }).format(minimum)}. ` : ''
  return value + PRICE_FLOOR_DICA
}
