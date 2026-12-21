import { describe, expect, it } from 'vitest'
import { parseCodeInput, searchTermOf } from './code-input'

describe('o que está no campo de código (PDV-02 CA 6, PDV-17)', () => {
  it('separa a quantidade do código e diz se é só dígitos', () => {
    expect(parseCodeInput(' 3*7891000100103 ')).toEqual({ quantity: '3', text: '7891000100103', isCode: true })
    expect(parseCodeInput('0,350 * MB00611')).toEqual({ quantity: '0,350', text: 'MB00611', isCode: false })
    expect(parseCodeInput('arroz')).toEqual({ quantity: null, text: 'arroz', isCode: false })
  })

  it('busca por trecho com 3 caracteres ou mais, também com dígitos curtos (pedaço do código interno ou PLU)', () => {
    expect(searchTermOf(parseCodeInput('ar'))).toBe('')
    expect(searchTermOf(parseCodeInput('arr'))).toBe('arr')
    expect(searchTermOf(parseCodeInput('00611'))).toBe('00611')
    expect(searchTermOf(parseCodeInput('2*00611'))).toBe('00611')
  })

  it('dígitos no tamanho de um código de barras nunca viram busca por trecho', () => {
    expect(searchTermOf(parseCodeInput('12345678'))).toBe('')
    expect(searchTermOf(parseCodeInput('7899999999999'))).toBe('')
  })
})
