/**
 * Regras do kit no front (CAT-09): as mesmas do servidor (KitRules), para avisar enquanto edita. Quem decide é o servidor (422 no campo).
 */

export const KIT_MAX_COMPONENTS = 30

export interface KitDraftLine {
  itemId: string
  label: string
  quantity: string
}

export const KIT_DICAS = {
  disponivel:
    'Quantos kits inteiros dá para montar com o disponível dos componentes (físico menos reservado). O menor entre os componentes manda; serviço não limita.',
  kit: 'O kit não tem estoque próprio: cada venda baixa os componentes, e o cancelamento e a devolução devolvem os componentes. O preço vem da tabela.',
}

const QTY = /^\d{1,6}([.,]\d{1,4})?$/

/** Quantidade por kit digitada (vírgula ou ponto) como número; nula quando inválida (maior que zero, até 4 casas). */
export function parseKitQuantity(value: string): number | null {
  const text = value.trim()
  if (!QTY.test(text)) return null
  const n = Number(text.replace(',', '.'))
  return n > 0 ? n : null
}

/** Primeiro problema da composição (ou nulo): de 1 a 30 componentes, sem repetir e com quantidade válida. */
export function kitDraftError(lines: KitDraftLine[]): string | null {
  if (lines.length === 0 || lines.length > KIT_MAX_COMPONENTS) return `O kit precisa de 1 a ${KIT_MAX_COMPONENTS} componentes.`
  if (lines.some((l) => !l.itemId)) return 'Escolha o item de cada componente.'
  if (new Set(lines.map((l) => l.itemId)).size !== lines.length) return 'O mesmo item foi informado duas vezes. Some as quantidades numa linha só.'
  if (lines.some((l) => parseKitQuantity(l.quantity) === null)) return 'Informe a quantidade por kit, maior que zero, com até 4 casas.'
  return null
}

const qty = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 })

/** Quantidade em pt-BR, sem zeros à direita. */
export const formatKitQuantity = (value: number) => qty.format(value)
