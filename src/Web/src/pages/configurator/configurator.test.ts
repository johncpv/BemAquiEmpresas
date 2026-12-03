import { describe, expect, it } from 'vitest'
import type { ColumnDoc, TableDoc } from '@/api/generated/model'
import {
  buildSaveInput, cellErrors, changeText, draftFrom, fieldMessages, hasForbiddenChars, isDirty, looksLikeHeader, newTable, normalizeNumber, parseTabular, previewPaste,
  serverTableErrors, situationChips, sortByUpto, suggestKey, uniqueKey, whatChanged,
} from './configurator'

const col = (key: string, label: string, kind: ColumnDoc['kind'], role: ColumnDoc['role']): ColumnDoc => ({ id: null, key, label, kind, role, unitLabel: null })
const range = (rows: string[][]): Pick<TableDoc, 'kind' | 'columns' | 'rows'> => ({ kind: 'Range', columns: [col('ate', 'Até', 'Number', 'Upto'), col('valor', 'Valor', 'Number', 'Value')], rows })
const exact = (rows: string[][]): Pick<TableDoc, 'kind' | 'columns' | 'rows'> => ({
  kind: 'Exact', columns: [col('codigo', 'Código', 'Item', 'Lookup'), col('valor', 'Valor', 'Number', 'Value')], rows,
})

describe('chave sugerida e números (CA 11 e 22)', () => {
  it('tira acento, usa minúsculas com _ e respeita o formato', () => {
    expect(suggestKey('Largura do vão (mm)')).toBe('largura_do_vao_mm')
    expect(suggestKey('  Ação  rápida ')).toBe('acao_rapida')
    expect(suggestKey('3 paradas')).toBe('c_3_paradas')
    expect(suggestKey('x'.repeat(60))).toHaveLength(40)
    expect(suggestKey('???')).toBe('')
  })

  it('não repete a chave já usada', () => {
    expect(uniqueKey('largura', ['altura'])).toBe('largura')
    expect(uniqueKey('largura', ['largura', 'largura_2'])).toBe('largura_3')
    expect(uniqueKey('a'.repeat(40), ['a'.repeat(40)])).toHaveLength(40)
  })

  it('aceita vírgula ou ponto, vazio e recusa texto', () => {
    expect(normalizeNumber('1.250,5')).toBe('1250.5')
    expect(normalizeNumber('3,10')).toBe('3.1')
    expect(normalizeNumber('2000')).toBe('2000')
    expect(normalizeNumber('')).toBe('')
    expect(normalizeNumber('abc')).toBeNull()
  })

  it('recusa aspas e caractere de controle (M-1)', () => {
    expect(hasForbiddenChars('aço "A"')).toBe(true)
    expect(hasForbiddenChars('linha\nquebrada')).toBe(true)
    expect(hasForbiddenChars('aço A36')).toBe(false)
  })
})

describe('tabelas técnicas: erros por célula e ordenação (CA 22)', () => {
  it('faixa: a coluna Até precisa crescer, estritamente, e estar preenchida', () => {
    const errors = cellErrors(range([['1000', '5'], ['1000', '6'], ['', '7'], ['2000', '8']]))
    expect(errors.map((e) => `${e.row}:${e.col}`)).toEqual(['1:0', '2:0'])
  })

  it('exata: combinação repetida e procurar por vazio; valor vazio não é erro', () => {
    const errors = cellErrors({ ...exact([['A', '1'], ['A', ''], ['', '3']]), columns: [col('codigo', 'Código', 'Text', 'Lookup'), col('valor', 'Valor', 'Number', 'Value')] })
    expect(errors.map((e) => e.message)).toEqual(['Combinação repetida (igual à linha 1).', 'Preencha a coluna Procurar por.'])
  })

  it('número inválido na célula numérica', () => {
    expect(cellErrors(range([['1000', 'x']])).map((e) => e.message)).toEqual(['Número inválido.'])
  })

  it('ordena pela coluna Até em ordem numérica e deixa a linha sem número no fim', () => {
    expect(sortByUpto(range([['1000', 'a'], ['200', 'b'], ['', 'c'], ['1,5', 'd']])).map((r) => r[1])).toEqual(['d', 'b', 'a', 'c'])
  })
})

describe('colar da planilha (CA 23)', () => {
  it('lê texto tabulado e detecta o cabeçalho pelos rótulos', () => {
    const matrix = parseTabular('Até\tValor\r\n1000\t5\r\n2000\t8\r\n')
    expect(matrix).toEqual([['Até', 'Valor'], ['1000', '5'], ['2000', '8']])
    expect(looksLikeHeader(matrix[0], range([]).columns)).toBe(true)
    expect(looksLikeHeader(['1000', '5'], range([]).columns)).toBe(false)
  })

  it('casa as colunas pela ordem e normaliza número', () => {
    const preview = previewPaste([['1.000,5', '3,2'], ['2000', '4']], range([]), new Map())
    expect(preview.errors).toEqual([])
    expect(preview.rows).toEqual([['1000.5', '3.2'], ['2000', '4']])
  })

  it('aponta número inválido, item não encontrado pelo código e combinação repetida', () => {
    const items = new Map<string, string | null>([['mp-1', 'id-1'], ['mp-9', null]])
    const preview = previewPaste([['MP-1', '2'], ['MP-1', '3'], ['MP-9', 'x']], exact([]), items)
    expect(preview.errors.map((e) => `${e.row}:${e.col}:${e.message}`)).toEqual([
      '1:0:Combinação repetida (igual à linha 1).', '2:0:Item não encontrado pelo código.', '2:1:Número inválido.',
    ])
    expect(preview.rows[0]).toEqual(['id-1', '2'])
  })

  it('conta as colunas a mais da planilha', () => {
    expect(previewPaste([['1', '2', '3']], range([]), new Map()).extraColumns).toBe(1)
  })
})

describe('salvar o rascunho (CA 26)', () => {
  const view = {
    version: 7,
    definition: { schemaVersion: 1, questions: [], constants: [] },
    tables: [{ ...newTable('Perfis', 'Range', []), id: 't1', version: 3, rows: [['1000', '5']] }],
  }
  it('manda só as tabelas novas ou alteradas, com a versão lida, e as excluídas à parte', () => {
    const base = draftFrom(view)
    const draft = draftFrom(view)
    expect(isDirty(base, draft)).toBe(false)
    expect(buildSaveInput(view, base, draft).input.tables).toEqual([])

    draft.tables[0] = { ...draft.tables[0], rows: [['1000', '6']] }
    draft.tables.push(newTable('Motores', 'Exact', ['perfis']))
    const { input, sentIndexes } = buildSaveInput(view, base, draft)
    expect(isDirty(base, draft)).toBe(true)
    expect(sentIndexes).toEqual([0, 1])
    expect(input.version).toBe(7)
    expect(input.tables[0]).toMatchObject({ id: 't1', version: 3 })
    expect(input.tables[1].id).toBeNull()

    const removed = { ...draft, tables: [] }
    expect(buildSaveInput(view, base, removed).input.removedTableIds).toEqual(['t1'])
  })

  it('célula vazia vai como nula e pergunta que não é de escolha não manda opções', () => {
    const base = draftFrom(view)
    const draft = draftFrom(view)
    draft.tables[0] = { ...draft.tables[0], rows: [['1000', '']] }
    expect(buildSaveInput(view, base, draft).input.tables[0].rows).toEqual([['1000', null]])
  })
})

describe('erros do servidor por campo e por tabela (CA 25)', () => {
  it('recorta o prefixo da lista', () => {
    expect(fieldMessages({ 'questions[0].key': ['Chave repetida.'], 'constants[1].label': ['x'] }, 'questions')).toEqual({ '[0].key': 'Chave repetida.' })
  })

  it('leva o índice da tabela enviada de volta ao da tela e acha a coluna pela chave', () => {
    const tables = [newTable('A', 'Range', []), newTable('B', 'Exact', [])]
    const out = serverTableErrors({ 'tables[0].rows[2].cells.codigo': ['Item não encontrado.'], 'tables[0].name': ['Nome repetido.'] }, [1], tables)
    expect(out.get(1)?.cells.get('2:0')).toBe('Item não encontrado.')
    expect(out.get(1)?.other.name).toBe('Nome repetido.')
    expect(out.has(0)).toBe(false)
  })
})

describe('lista e conflito', () => {
  it('situação: rascunho, liberado e rascunho da revisão seguinte', () => {
    expect(situationChips({ releasedRevision: null, draftRevision: 0, isActive: true })).toEqual([{ label: 'Rascunho', tone: 'info' }])
    expect(situationChips({ releasedRevision: 2, draftRevision: null, isActive: true }).map((c) => c.label)).toEqual(['Liberado rev. 2'])
    expect(situationChips({ releasedRevision: 2, draftRevision: 3, isActive: false }).map((c) => c.label)).toEqual(['Liberado rev. 2', 'Rascunho da rev. 3', 'Inativo'])
  })

  it('"Ver o que mudou" conta incluídas, alteradas e excluídas', () => {
    const q = (id: string, label: string) => ({ id, key: id, label, kind: 'Decimal' as const, unitLabel: null, isRequired: true, min: null, max: null, options: null, defaultValue: null, groupName: null, answeredBy: 'Sales' as const, isCommercial: false, inSpecification: true, checkOnQuality: false, helpText: null })
    const opened = draftFrom({ definition: { schemaVersion: 1, questions: [q('a', 'A'), q('b', 'B')], constants: [] }, tables: [] })
    const current = draftFrom({ definition: { schemaVersion: 1, questions: [q('a', 'A2'), q('c', 'C')], constants: [] }, tables: [] })
    const changed = whatChanged(opened, current)
    expect(changed.questions).toEqual({ added: 1, removed: 1, changed: 1 })
    expect(changeText('Perguntas', changed.questions)).toBe('Perguntas: 1 incluída, 1 alterada, 1 excluída')
    expect(changeText('Tabelas técnicas', changed.tables)).toBe('Tabelas técnicas: sem mudança')
  })
})
