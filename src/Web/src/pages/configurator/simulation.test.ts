import { describe, expect, it } from 'vitest'
import type { QuestionDoc, SimLine } from '@/api/generated/model'
import { QuestionKind } from '@/api/generated/model'
import { buildAnswers, copyListText, neutralizeCell, outcomeLabel, parseExpectedText, previewExpected, releaseNote, toScenarioAnswers } from './simulation'

const question = (over: Partial<QuestionDoc>): QuestionDoc => ({
  id: 'q', key: 'largura', label: 'Largura', kind: QuestionKind.Decimal, isRequired: true, answeredBy: 'Sales', isCommercial: false, inSpecification: true, checkOnQuality: false, ...over,
}) as QuestionDoc

describe('simulação (CFG-02b)', () => {
  it('confere obrigatória, mínimo e número em texto brasileiro antes de chamar o servidor', () => {
    const q = [question({ min: 1000 })]
    expect(buildAnswers(q, { largura: '' }).errors.largura).toBe('Informe um valor.')
    expect(buildAnswers(q, { largura: '900' }).errors.largura).toContain('mínimo')
    expect(buildAnswers(q, { largura: '1.250,5' }).body.largura).toBe(1250.5)
  })

  it('"Salvar estas respostas" guarda número com ponto e deixa de fora o que não foi respondido', () => {
    const q = [question({}), question({ id: 'q2', key: 'porta', kind: QuestionKind.Option, isRequired: false })]
    expect(toScenarioAnswers(q, { largura: '1250,5', porta: '' })).toEqual([{ key: 'largura', value: '1250.5' }])
  })

  it('"Copiar a lista" neutraliza célula que a planilha leria como fórmula', () => {
    expect(neutralizeCell('=SOMA(A1)')).toBe("'=SOMA(A1)")
    expect(neutralizeCell('a\tb')).toBe('a b')
    expect(neutralizeCell('"=1+1')).toBe("'\"=1+1")
    const lines = [{ item: { code: '-X1', name: '@nome', unitCode: 'UN' }, quantity: 2.5 }] as unknown as SimLine[]
    expect(copyListText(lines)).toBe("'-X1\t'@nome\t2,5\tUN")
  })

  it('cola a lista esperada com cabeçalho, aponta código desconhecido, quantidade inválida e repetido', () => {
    const matrix = parseExpectedText('Código\tQtd\nA1\t2,5\nB2\tx\nA1\t1\nZZ\t1')
    expect(matrix).toHaveLength(4)
    const resolved = new Map([['a1', { id: 'i1' }], ['b2', { id: 'i2' }]]) as never
    const preview = previewExpected(matrix, resolved)
    expect(preview.rows[0].errors).toEqual([])
    expect(preview.rows[1].errors).toContain('Quantidade inválida.')
    expect(preview.rows[2].errors[0]).toContain('repetido')
    expect(preview.rows[3].errors[0]).toContain('não encontrado')
    expect(preview.errorCount).toBe(3)
  })

  it('a nota de liberar conta os cenários com diferença e diz quando ainda não rodou', () => {
    expect(releaseNote(0, null)).toBeNull()
    expect(releaseNote(3, null)).toContain('ainda não rodados')
    const outcomes = new Map([
      ['a', { kind: 'done', status: 'Equal', differences: 0, hasPending: false }],
      ['b', { kind: 'done', status: 'Different', differences: 2, hasPending: false }],
    ]) as never
    expect(releaseNote(2, outcomes)).toBe('1 de 2 cenários com diferença.')
    expect(outcomeLabel({ kind: 'done', status: 'Different', differences: 2, hasPending: false })).toBe('2 diferenças')
  })
})
