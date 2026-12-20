/**
 * O que o operador digita (ou o leitor escreve) no campo de código (PDV-02 CA 6): `3*7891234567895` lança 3 do código; `1,5*789...` lança
 * 1,5 (pesável). Sem `*`, a quantidade vem da embalagem do código (CA 2) ou é 1. Só dígitos é código de barras ou PLU; com letras, é o código interno do item quando bate exato (PDV-17) e, senão, busca pelo nome.
 */
export interface CodeInput {
  /** Quantidade antes do `*` (texto como digitado) ou null. */
  quantity: string | null
  /** O resto: código ou texto da busca. */
  text: string
  /** Só dígitos (código de barras, PLU). */
  isCode: boolean
}

export function parseCodeInput(raw: string): CodeInput {
  const value = raw.trim()
  const match = /^(\d+(?:[.,]\d+)?)\s*\*\s*(.*)$/.exec(value)
  const quantity = match ? match[1] : null
  const text = (match ? match[2] : value).trim()
  return { quantity, text, isCode: /^\d+$/.test(text) }
}

/** Menor código de barras (EAN-8): com 8 dígitos ou mais, o que foi digitado ou lido é um código inteiro. */
export const BARCODE_MIN_DIGITS = 8

/**
 * PDV-17: o texto da busca por trecho (nome, PLU ou código interno) para o que está no campo, ou vazio quando não se busca: menos de 3
 * caracteres, ou só dígitos no tamanho de um código de barras. Um código de barras que não existe nunca vira sugestão de outro produto: a
 * leitura do leitor ou é o código exato, ou é "Produto não encontrado".
 */
export function searchTermOf(input: CodeInput): string {
  if (input.text.length < 3) return ''
  return input.isCode && input.text.length >= BARCODE_MIN_DIGITS ? '' : input.text
}
