import { describe, expect, it } from 'vitest'
import { renamesOf } from './rename'

const draft = (questions: { id?: string; key: string }[], constants: { id?: string; key: string }[] = [], variables: { id?: string; key: string }[] = []) => ({ questions, constants, variables })

describe('renamesOf', () => {
  it('acha a chave trocada pelo id em pergunta, constante técnica e cálculo', () => {
    const base = draft([{ id: 'q1', key: 'largura' }], [{ id: 'c1', key: 'folga' }], [{ id: 'v1', key: 'area' }])
    const next = draft([{ id: 'q1', key: 'vao' }], [{ id: 'c1', key: 'folga' }], [{ id: 'v1', key: 'area_total' }])

    expect(renamesOf(base, next)).toEqual([{ id: 'q1', newKey: 'vao' }, { id: 'v1', newKey: 'area_total' }])
  })

  it('valor novo, chave vazia e nada trocado não contam', () => {
    const base = draft([{ id: 'q1', key: 'largura' }])

    expect(renamesOf(base, draft([{ id: 'q1', key: 'largura' }, { key: 'novo' }]))).toEqual([])
    expect(renamesOf(base, draft([{ id: 'q1', key: '' }]))).toEqual([])
  })
})
