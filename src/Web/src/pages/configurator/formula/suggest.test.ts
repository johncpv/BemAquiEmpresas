import { describe, expect, it } from 'vitest'
import type { FormulaFunctionDoc } from '@/api/generated/model'
import type { ScopeOption } from '../rules'
import { applySuggestion, functionAt, suggest } from './suggest'

const functions: FormulaFunctionDoc[] = [
  { name: 'SE', signature: 'SE(condição; então; senão)', summary: 'Escolhe um resultado.', example: 'SE(a > 1; 2; 1)', resultType: 'Any' },
  { name: 'BUSCAR', signature: 'BUSCAR(tabela; coluna; chave1; …)', summary: 'Lê a tabela.', example: 'BUSCAR(t; c; k)', resultType: 'Any' },
  { name: 'BUSCAR_FAIXA', signature: 'BUSCAR_FAIXA(tabela; coluna; valor)', summary: 'Lê por faixa.', example: 'BUSCAR_FAIXA(t; c; v)', resultType: 'Any' },
  { name: 'MAXIMO', signature: 'MAXIMO(a; b; …)', summary: 'O maior.', example: 'MAXIMO(a; b)', resultType: 'Number' },
]

const scope: ScopeOption[] = [
  { id: '1', kind: 'question', key: 'largura', label: 'Largura do vão', unit: 'mm', type: 'number' },
  { id: '2', kind: 'constant', key: 'folga_cabo', label: 'Folga do cabo', unit: 'm', type: 'number' },
  { id: '3', kind: 'calculation', key: 'area', label: 'Área', unit: 'm²', type: 'number' },
  { id: '4', kind: 'question', key: 'tipo', label: 'Tipo de porta', unit: null, type: 'text' },
]

const tables = [
  { key: 'dobradicas', name: 'Dobradiças', kind: 'Exact' as const, columns: [
    { id: 'c1', key: 'tipo', label: 'Tipo', kind: 'Text' as const, role: 'Lookup' as const, unitLabel: null },
    { id: 'c2', key: 'peso', label: 'Peso', kind: 'Number' as const, role: 'Value' as const, unitLabel: 'kg' },
  ] },
  { key: 'motores', name: 'Motores', kind: 'Range' as const, columns: [] },
]

const run = (text: string, caret = text.length, force = false) => suggest({ text, caret, scope, tables, functions, force })

describe('sugestões da fórmula livre', () => {
  it('sugere pergunta, constante e cálculo pelo começo da chave ou pelo rótulo, com tipo e unidade', () => {
    const result = run('lar')
    expect(result.items.map((i) => i.insert)).toEqual(['largura'])
    expect(result.items[0]).toMatchObject({ kind: 'question', type: 'número', unit: 'mm', label: 'Largura do vão' })
    expect(run('cabo').items.map((i) => i.insert)).toEqual(['folga_cabo'])
    expect(run('a').items[0].insert).toBe('area')
  })

  it('palavra em maiúsculas sugere função com a assinatura; minúscula, só valores', () => {
    const upper = run('MA')
    expect(upper.items).toHaveLength(1)
    expect(upper.items[0]).toMatchObject({ kind: 'function', insert: 'MAXIMO(', detail: 'MAXIMO(a; b; …)', type: 'número' })
    expect(run('ma').items.every((i) => i.kind !== 'function')).toBe(true)
  })

  it('dentro de BUSCAR: o primeiro argumento sugere tabelas e o segundo, as colunas da tabela escolhida', () => {
    expect(run('BUSCAR(').items).toEqual([]) // sem nada digitado não abre sozinha
    expect(run('BUSCAR(do').items.map((i) => [i.kind, i.insert])).toEqual([['table', 'dobradicas']])
    const columns = run('BUSCAR(dobradicas; pe')
    expect(columns.items.map((i) => [i.kind, i.insert, i.unit])).toEqual([['column', 'peso', 'kg']])
    expect(run('BUSCAR_FAIXA(mot').items.map((i) => i.insert)).toEqual(['motores'])
  })

  it('a partir do terceiro argumento do BUSCAR voltam os valores', () => {
    expect(run('BUSCAR(dobradicas; peso; lar').items.map((i) => i.insert)).toEqual(['largura'])
  })

  it('não sugere dentro de texto entre aspas nem em número', () => {
    expect(run('tipo = "lar').items).toEqual([])
    expect(run('12').items).toEqual([])
  })

  it('Ctrl+Espaço mostra tudo mesmo sem nada digitado, com limite', () => {
    const all = suggest({ text: 'SE(', caret: 3, scope, tables, functions, force: true, limit: 5 })
    expect(all.items).toHaveLength(5)
  })

  it('aceitar troca só a palavra e põe o cursor depois do que entrou', () => {
    const result = run('area * lar', 10)
    const applied = applySuggestion('area * lar', result, result.items[0])
    expect(applied).toEqual({ text: 'area * largura', caret: 14 })
    const fn = run('SE(a > 1; MA')
    expect(applySuggestion('SE(a > 1; MA', fn, fn.items[0])).toEqual({ text: 'SE(a > 1; MAXIMO(', caret: 17 })
  })

  it('a função em foco é a da palavra sob o cursor ou a chamada aberta em que ele está', () => {
    expect(functionAt('SE(a > 1; 2; 1)', 1, functions)?.name).toBe('SE')
    expect(functionAt('SE(a > 1; MAXIMO(a; b); 1)', 12, functions)?.name).toBe('MAXIMO')
    expect(functionAt('SE(a > 1; MAXIMO(a; b); 1)', 19, functions)?.name).toBe('MAXIMO')
    expect(functionAt('SE(a > 1; MAXIMO(a; b); 1)', 22, functions)?.name).toBe('SE')
    expect(functionAt('largura * 2', 3, functions)).toBeUndefined()
  })
})
