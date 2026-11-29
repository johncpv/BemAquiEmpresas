import { describe, expect, it } from 'vitest'
import { applyTermsAction, insertField } from './terms-editor'

describe('applyTermsAction', () => {
  it('envolve a seleção em negrito', () => {
    expect(applyTermsAction('ola mundo', 4, 9, 'bold')).toEqual({ text: 'ola **mundo**', start: 6, end: 11 })
  })

  it('sem seleção, negrito traz um texto para trocar', () => {
    expect(applyTermsAction('', 0, 0, 'bold').text).toBe('**texto**')
  })

  it('troca a marcação da linha e numera várias linhas', () => {
    expect(applyTermsAction('# Antes', 3, 3, 'clause').text).toBe('## Antes')
    expect(applyTermsAction('a\nb\nc', 0, 5, 'numbered').text).toBe('1. a\n2. b\n3. c')
    expect(applyTermsAction('x\n- y', 3, 3, 'title').text).toBe('x\n# y')
  })
})

describe('insertField', () => {
  it('insere o campo no cursor e move o cursor para depois dele', () => {
    expect(insertField('Para .', 5, 5, 'cliente')).toEqual({ text: 'Para {cliente}.', start: 14, end: 14 })
  })
})
