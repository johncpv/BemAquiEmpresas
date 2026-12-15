import { describe, expect, it } from 'vitest'
import type { FieldSpec, QuestionDoc, VariableDoc } from '@/api/generated/model'
import { cleanParams, defaultParams, phraseOf, scopeOptions, valueText } from './rules'

const ctx = {
  scope: [{ id: 'q1', kind: 'question' as const, key: 'largura', label: 'Largura', type: 'number' as const }],
  tables: [{ id: 't1', name: 'Motores', columns: [] }],
  itemName: (id: string) => `Item ${id}`,
}
const ref = (id: string) => ({ ref: id })

describe('regras prontas na tela (CFG-02a)', () => {
  it('a frase usa o rótulo do valor e some com o que foi removido', () => {
    expect(phraseOf('PerUnit', { multiplier: 2, base: ref('q1') }, ctx)).toBe('2 por Largura')
    expect(valueText(ref('sumiu'), ctx)).toBe('(valor removido)')
    expect(phraseOf('Always', {}, ctx)).toBe('sempre')
    expect(phraseOf('Free', { formula: 'a * 2' }, ctx)).toBe('a * 2')
  })

  it('a frase da área mostra a perda só quando existe', () => {
    expect(phraseOf('Area', { width: ref('q1'), height: ref('q1'), loss: { number: 8 } }, ctx)).toBe('Largura × Largura, com 8% de perda')
    expect(phraseOf('Area', { width: ref('q1'), height: ref('q1') }, ctx)).toBe('Largura × Largura')
  })

  it('cleanParams tira o vazio e o que o tipo não pede', () => {
    const fields = [{ name: 'quantity', type: 'number' }, { name: 'note', type: 'text' }] as unknown as FieldSpec[]
    expect(cleanParams(fields, { quantity: 4, note: '', extra: 'x' })).toEqual({ quantity: 4 })
  })

  it('defaultParams respeita o mínimo de linhas das listas', () => {
    const fields = [{ name: 'cases', type: 'list', minItems: 2, fields: [{ name: 'value', type: 'value' }] }] as unknown as FieldSpec[]
    expect(defaultParams(fields)).toEqual({ cases: [{}, {}] })
  })

  it('só entra no escopo o que já tem id e o cálculo leva o tipo do resultado', () => {
    const questions = [{ id: 'q1', key: 'l', label: 'Largura', kind: 'Decimal', unitLabel: 'mm', options: null }, { id: null, key: 'nova', label: 'Nova', kind: 'Boolean' }] as unknown as QuestionDoc[]
    const variables = [{ id: 'v1', key: 'pesado', label: 'Pesado', resultType: 'Logical' }] as unknown as VariableDoc[]
    const scope = scopeOptions(questions, [], variables)
    expect(scope.map((s) => s.id)).toEqual(['q1', 'v1'])
    expect(scope[1]).toMatchObject({ kind: 'calculation', type: 'logical' })
  })
})
