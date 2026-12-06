/** Textos e regras puras do "Conforme contrato" (CFG-04c); o texto do item é sempre texto puro, escapado pelo React. */
export const CONTRACT_SECTION = 'Conforme contrato'
export const CONTRACT_DIFFERS = 'difere do contrato: aditivo pendente'
export const CONTRACT_DICA = 'Itens tirados da especificação que foi vendida. Confira cada um contra o que foi feito. Não são editados aqui: quem precisa mudar revisa o memorial de cálculo antes da OS começar.'

/** Separa os itens do roteiro dos "Conforme contrato" (a seção só existe com itens). */
export function splitContract<T extends { fromContract?: boolean }>(items: readonly T[]): { own: T[]; contract: T[] } {
  return { own: items.filter((i) => !i.fromContract), contract: items.filter((i) => i.fromContract) }
}

/** O memorial de origem do grupo (todos os itens vêm do mesmo), para o título. */
export function contractMemorial(items: readonly { contractMemorial?: string | null }[]): string | null {
  return items.find((i) => i.contractMemorial)?.contractMemorial ?? null
}
