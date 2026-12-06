import type { FormulaFunctionDoc, TableDoc } from '@/api/generated/model'
import type { ScopeOption } from '../rules'

/** Uma sugestão do editor da fórmula livre (CFG-02d CA 1): o que aparece na lista e o que entra no texto. */
export interface Suggestion {
  id: string
  /** O que vai para o texto no lugar da palavra digitada. */
  insert: string
  label: string
  kind: 'question' | 'constant' | 'calculation' | 'function' | 'table' | 'column'
  /** Tipo do valor em português ("número", "texto", "lógico", "item"), quando se conhece. */
  type?: string
  unit?: string | null
  /** Texto de apoio: assinatura da função, chave do valor, ou a tabela da coluna. */
  detail?: string
}

export interface SuggestionResult {
  items: Suggestion[]
  /** A palavra digitada vai de `from` a `to` e é trocada pela sugestão aceita. */
  from: number
  to: number
}

export const KIND_LABEL: Record<Suggestion['kind'], string> = {
  question: 'Pergunta', constant: 'Constante técnica', calculation: 'Cálculo', function: 'Função', table: 'Tabela', column: 'Coluna',
}

const TYPE_LABEL: Record<string, string> = { number: 'número', text: 'texto', logical: 'lógico', item: 'item', any: 'qualquer tipo', Number: 'número', Text: 'texto', Logical: 'lógico', Item: 'item', Any: 'qualquer tipo' }

export const typeLabel = (type: string | null | undefined) => (type ? TYPE_LABEL[type] ?? type : '')

const isWordChar = (c: string | undefined) => !!c && /[A-Za-z0-9_]/.test(c)

interface Frame {
  fn: string
  /** Início do texto de cada argumento até aqui (o primeiro começa depois do parêntese). */
  starts: number[]
}

interface Scan {
  frames: Frame[]
  inString: boolean
}

/** Percorre o texto até o cursor guardando as chamadas abertas e o argumento em que o cursor está; texto entre aspas não conta. */
function scan(text: string, caret: number): Scan {
  const frames: Frame[] = []
  let inString = false
  for (let i = 0; i < caret && i < text.length; i++) {
    const c = text[i]
    if (c === '"') { inString = !inString; continue }
    if (inString) continue
    if (c === '(') {
      let s = i
      while (s > 0 && /[A-Z_]/.test(text[s - 1])) s--
      frames.push({ fn: text.slice(s, i), starts: [i + 1] })
    } else if (c === ')') frames.pop()
    else if (c === ';' && frames.length > 0) frames[frames.length - 1].starts.push(i + 1)
  }
  return { frames, inString }
}

/** Sugestões para o texto e o cursor atuais: valores (pergunta, constante e cálculo), funções e, dentro de BUSCAR e BUSCAR_FAIXA, tabelas e colunas. */
export function suggest(args: {
  text: string
  caret: number
  scope: readonly ScopeOption[]
  tables: readonly Pick<TableDoc, 'key' | 'name' | 'kind' | 'columns'>[]
  functions: readonly FormulaFunctionDoc[]
  /** Pede a lista mesmo sem nada digitado (Ctrl+Espaço). */
  force?: boolean
  limit?: number
}): SuggestionResult {
  const { text, caret, scope, tables, functions, force = false, limit = 12 } = args
  let from = caret
  while (from > 0 && isWordChar(text[from - 1])) from--
  let to = caret
  while (to < text.length && isWordChar(text[to])) to++
  const prefix = text.slice(from, caret)
  const none: SuggestionResult = { items: [], from, to }
  const { frames, inString } = scan(text, from)
  if (inString || (prefix === '' && !force) || /^[0-9]/.test(prefix)) return none
  const frame = frames[frames.length - 1]
  const argument = frame ? frame.starts.length - 1 : -1
  const lookup = frame?.fn === 'BUSCAR' || frame?.fn === 'BUSCAR_FAIXA'
  const lower = prefix.toLowerCase()
  const starts = (value: string) => value.toLowerCase().startsWith(lower)
  const items: Suggestion[] = []

  if (lookup && argument === 0) {
    for (const t of tables) if (!prefix || starts(t.key) || t.name.toLowerCase().includes(lower)) items.push({ id: `t:${t.key}`, insert: t.key, label: t.name, kind: 'table', detail: t.key })
    return { items: items.slice(0, limit), from, to }
  }

  if (lookup && argument === 1) {
    const tableKey = text.slice(frame.starts[0], frame.starts[1] - 1).trim()
    const table = tables.find((t) => t.key === tableKey)
    for (const c of table?.columns ?? []) {
      if (!prefix || starts(c.key) || c.label.toLowerCase().includes(lower)) {
        items.push({ id: `c:${c.key}`, insert: c.key, label: c.label, kind: 'column', type: typeLabel(c.kind === 'Number' ? 'number' : c.kind === 'Item' ? 'item' : 'text'), unit: c.unitLabel, detail: `${table?.name ?? ''} · ${c.key}` })
      }
    }
    return { items: items.slice(0, limit), from, to }
  }

  const upper = prefix !== '' && prefix[0] === prefix[0].toUpperCase() && /[A-Z]/.test(prefix[0])
  if (prefix === '' || !upper) {
    for (const o of scope) {
      if (!prefix || starts(o.key) || o.label.toLowerCase().includes(lower)) {
        items.push({ id: `v:${o.id}`, insert: o.key, label: o.label, kind: o.kind, type: typeLabel(o.type), unit: o.unit, detail: o.key })
      }
    }
  }

  if (prefix === '' || upper) {
    for (const f of functions) if (!prefix || starts(f.name)) items.push({ id: `f:${f.name}`, insert: `${f.name}(`, label: f.name, kind: 'function', type: typeLabel(f.resultType), detail: f.signature })
  }

  // Quem começa igual vem antes de quem só contém o trecho; depois, a ordem natural.
  const rank = (s: Suggestion) => (starts(s.insert) ? 0 : 1)
  return { items: items.map((s, i) => ({ s, i })).sort((a, b) => rank(a.s) - rank(b.s) || a.i - b.i).map((x) => x.s).slice(0, limit), from, to }
}

/** A função em foco: a palavra sob o cursor, se for função; senão a chamada aberta mais interna em que o cursor está (CA 3). */
export function functionAt(text: string, caret: number, functions: readonly FormulaFunctionDoc[]): FormulaFunctionDoc | undefined {
  let from = caret
  while (from > 0 && isWordChar(text[from - 1])) from--
  let to = caret
  while (to < text.length && isWordChar(text[to])) to++
  const word = text.slice(from, to)
  const direct = functions.find((f) => f.name === word)
  if (direct) return direct
  const { frames, inString } = scan(text, caret)
  if (inString && frames.length === 0) return undefined
  for (let i = frames.length - 1; i >= 0; i--) {
    const found = functions.find((f) => f.name === frames[i].fn)
    if (found) return found
  }
  return undefined
}

/** Aplica a sugestão aceita: troca a palavra e devolve o texto novo e o cursor (depois do `(`, no caso de função). */
export function applySuggestion(text: string, result: Pick<SuggestionResult, 'from' | 'to'>, suggestion: Suggestion): { text: string; caret: number } {
  const next = text.slice(0, result.from) + suggestion.insert + text.slice(result.to)
  return { text: next, caret: result.from + suggestion.insert.length }
}
