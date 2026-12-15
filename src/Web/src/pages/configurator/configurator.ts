import type { CheckDoc, ColumnDoc, RoutingReferenceDoc, RoutingRuleDoc, ConfiguratorSummary, ConstantDoc, DefinitionDoc, LineDoc, ProductRuleDoc, QuestionDoc, RevisionView, SaveRevisionInput, ScenarioDoc, TableDoc, VariableDoc } from '@/api/generated/model'
import { ColumnKind, ColumnRole, QuestionKind, TableKind } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'
import { parseBrDecimal } from '@/lib/decimal'

/** Limites do documento (03-linguagem §9; CA 35): a tela já recusa antes de o servidor recusar. */
export const LIMITS = { questions: 100, constants: 200, tables: 50, columns: 30, rows: 2000, options: 50, variables: 300, lines: 500, checks: 100 } as const

export const DEFAULT_NOTICE = 'Os cálculos deste configurador são uma sugestão feita pelas regras da empresa e precisam ser validados pela Engenharia. Não substituem o projeto técnico nem a ART.'

export const QUESTION_KIND_LABEL: Record<string, string> = { Integer: 'Número inteiro', Decimal: 'Número decimal', Option: 'Opção', Boolean: 'Sim ou não' }
export const COLUMN_KIND_LABEL: Record<string, string> = { Number: 'Número', Text: 'Texto', Item: 'Item' }
export const COLUMN_ROLE_LABEL: Record<string, string> = { Lookup: 'Procurar por', Upto: 'Até', Value: 'Valor' }
export const TABLE_KIND_LABEL: Record<string, string> = { Exact: 'Exata', Range: 'Por faixa' }

/** Rascunho local da tela: a definição e as tabelas como o usuário as vê (célula vazia é texto vazio). */
export interface Draft {
  questions: QuestionDoc[]
  constants: ConstantDoc[]
  tables: TableDoc[]
  variables: VariableDoc[]
  productRule: ProductRuleDoc | null
  lines: LineDoc[]
  checks: CheckDoc[]
  /** Cenários de teste (CFG-02b): guardados na definição; quem os muda é o painel Simular. */
  scenarios: ScenarioDoc[]
  /** Regras de roteiro (CFG-06), uma por letra de etapa. */
  routingRules: RoutingRuleDoc[]
  /** Roteiro de referência da aba Roteiro (só para listar as etapas). */
  routingReference: RoutingReferenceDoc | null
}

/** Chave sugerida do rótulo (CA 11): sem acento, minúsculas com `_`, formato `[a-z][a-z0-9_]{0,39}`. */
export function suggestKey(label: string): string {
  let key = label.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '')
  if (key === '') return ''
  if (!/^[a-z]/.test(key)) key = 'c_' + key
  return key.slice(0, 40).replace(/_+$/, '')
}

/** Primeira chave livre a partir da sugerida (`largura`, `largura_2`, …), respeitando os 40 caracteres. */
export function uniqueKey(base: string, taken: Iterable<string>): string {
  const used = new Set(taken)
  if (base === '') return ''
  if (!used.has(base)) return base
  for (let n = 2; n < 10_000; n++) {
    const suffix = `_${n}`
    const candidate = base.slice(0, 40 - suffix.length) + suffix
    if (!used.has(candidate)) return candidate
  }
  return base
}

/** Número digitado ou colado (vírgula ou ponto) em texto invariável; vazio dá "" e texto inválido dá null. */
export function normalizeNumber(text: string): string | null {
  const trimmed = text.trim()
  if (trimmed === '') return ''
  const parsed = parseBrDecimal(trimmed, 6)
  if (parsed === null) return null
  return parsed.includes('.') ? parsed.replace(/0+$/, '').replace(/\.$/, '') : parsed
}

/** Aspas e caractere de controle são recusados em texto que pode virar literal de fórmula (CA 13). */
export const hasForbiddenChars = (text: string) => [...text].some((ch) => { const code = ch.charCodeAt(0); return ch === '"' || ch === '“' || ch === '”' || code < 32 || code === 127 })

const emptyToNull = (cell: string) => (cell === '' ? null : cell)

/** Linha do servidor para a tela: célula nula vira texto vazio. */
const fromWireRows = (rows: readonly (readonly (string | null)[])[]) => rows.map((r) => r.map((c) => c ?? ''))

export function draftFrom(view: Pick<RevisionView, 'definition' | 'tables'>): Draft {
  return {
    questions: view.definition.questions.map((q) => ({ ...q })),
    constants: view.definition.constants.map((c) => ({ ...c })),
    tables: view.tables.map((t) => ({ ...t, columns: t.columns.map((c) => ({ ...c })), rows: fromWireRows(t.rows) })),
    variables: (view.definition.variables ?? []).map((v) => ({ ...v })),
    productRule: view.definition.productRule ? { ...view.definition.productRule } : null,
    lines: (view.definition.lines ?? []).map((l) => ({ ...l })),
    checks: (view.definition.checks ?? []).map((c) => ({ ...c })),
    scenarios: (view.definition.scenarios ?? []).map((s) => ({ ...s })),
    routingRules: (view.definition.routingRules ?? []).map((r) => ({ ...r })),
    routingReference: view.definition.routingReference ? { ...view.definition.routingReference } : null,
  }
}

const sameJson = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b)

export function isDirty(base: Draft, draft: Draft): boolean {
  return !sameJson(base.questions, draft.questions) || !sameJson(base.constants, draft.constants) || !sameJson(base.tables, draft.tables)
    || !sameJson(base.variables, draft.variables) || !sameJson(base.productRule, draft.productRule) || !sameJson(base.lines, draft.lines) || !sameJson(base.checks, draft.checks)
    || !sameJson(base.scenarios, draft.scenarios) || !sameJson(base.routingRules, draft.routingRules) || !sameJson(base.routingReference, draft.routingReference)
}

/** Corpo do "Salvar rascunho" (CA 26): a definição inteira e só as tabelas novas ou alteradas, cada uma com a versão que foi lida. */
export function buildSaveInput(view: Pick<RevisionView, 'version' | 'definition'>, base: Draft, draft: Draft): { input: SaveRevisionInput; sentIndexes: number[] } {
  const baseById = new Map(base.tables.map((t) => [t.id, t]))
  const sentIndexes: number[] = []
  const tables: TableDoc[] = []
  draft.tables.forEach((t, index) => {
    const before = t.id ? baseById.get(t.id) : undefined
    if (before && sameJson(before, t)) return
    sentIndexes.push(index)
    tables.push({ ...t, rows: t.rows.map((r) => r.map(emptyToNull)) as unknown as string[][] })
  })
  const kept = new Set(draft.tables.map((t) => t.id))
  const removed = base.tables.filter((t) => t.id && !kept.has(t.id)).map((t) => t.id as string)
  const definition: DefinitionDoc = {
    schemaVersion: view.definition.schemaVersion,
    questions: draft.questions.map((q) => ({
      ...q,
      options: q.kind === QuestionKind.Option ? q.options ?? [] : null,
      min: q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal ? q.min : null,
      max: q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal ? q.max : null,
    })),
    constants: draft.constants,
    variables: draft.variables,
    productRule: draft.productRule,
    lines: draft.lines,
    checks: draft.checks,
    scenarios: draft.scenarios,
    routingRules: draft.routingRules,
    routingReference: draft.routingReference,
  }
  return { input: { version: view.version, definition, tables, removedTableIds: removed }, sentIndexes }
}

/** Contagens do roteiro de montagem e da faixa de saúde (CA 19 e 33), calculadas do rascunho que está na tela. */
export function healthOf(draft: Draft) {
  const emptyConstants = draft.constants.filter((c) => c.value === null || c.value === undefined).length
  const toValidate = draft.constants.filter((c) => c.validationStatus !== 'Validated').length
  const emptyCells = draft.tables.reduce((sum, t) => {
    const valueColumns = t.columns.map((c, i) => (c.role === ColumnRole.Value ? i : -1)).filter((i) => i >= 0)
    return sum + t.rows.reduce((n, row) => n + valueColumns.filter((i) => (row[i] ?? '') === '').length, 0)
  }, 0)
  return { questions: draft.questions.length, constants: draft.constants.length, emptyConstants, toValidate, tables: draft.tables.length, emptyCells }
}

export const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`

/** Chips da situação na lista (CA 3): "Rascunho", "Liberado rev. N", "Rascunho da rev. N+1". */
export function situationChips(r: Pick<ConfiguratorSummary, 'releasedRevision' | 'draftRevision' | 'isActive'>): { label: string; tone: StatusTone }[] {
  const chips: { label: string; tone: StatusTone }[] = []
  const released = r.releasedRevision !== null && r.releasedRevision !== undefined
  const draft = r.draftRevision !== null && r.draftRevision !== undefined
  if (released) chips.push({ label: `Liberado rev. ${r.releasedRevision}`, tone: 'ok' })
  if (draft) chips.push({ label: released ? `Rascunho da rev. ${r.draftRevision}` : 'Rascunho', tone: 'info' })
  if (!r.isActive) chips.push({ label: 'Inativo', tone: 'neutral' })
  return chips
}

export const editorPath = (id: string) => `/app/configurador/modelos/${id}`

/** Pergunta nova com o mais provável já preenchido (propositivo). */
export function newQuestion(groupName: string | null): QuestionDoc {
  return {
    id: null, key: '', label: '', kind: QuestionKind.Decimal, unitLabel: null, isRequired: true, min: null, max: null, options: null, defaultValue: null,
    groupName, answeredBy: 'Sales', isCommercial: false, inSpecification: true, checkOnQuality: false, helpText: null,
  }
}

export const newConstant = (): ConstantDoc => ({ id: null, key: '', label: '', value: null, unitLabel: null, notes: null, validationStatus: 'ToValidate', validatedAt: null, validatedBy: null })

/** Tabela nova com as colunas mínimas válidas do tipo (CA 20 e 21). */
export function newTable(name: string, kind: TableDoc['kind'], takenKeys: Iterable<string>): TableDoc {
  const columns: ColumnDoc[] = kind === TableKind.Range
    ? [{ id: null, key: 'ate', label: 'Até', kind: ColumnKind.Number, role: ColumnRole.Upto, unitLabel: null }, { id: null, key: 'valor', label: 'Valor', kind: ColumnKind.Number, role: ColumnRole.Value, unitLabel: null }]
    : [{ id: null, key: 'codigo', label: 'Procurar por', kind: ColumnKind.Text, role: ColumnRole.Lookup, unitLabel: null }, { id: null, key: 'valor', label: 'Valor', kind: ColumnKind.Number, role: ColumnRole.Value, unitLabel: null }]
  return { id: null, version: null, key: uniqueKey(suggestKey(name) || 'tabela', takenKeys), name, kind, notes: null, columns, rows: [] }
}

// ---- Tabelas técnicas: validação local, ordenação e colagem (CA 22 e 23) ----

export interface CellError { row: number; col: number; message: string }

const isNumeric = (c: ColumnDoc) => c.kind === ColumnKind.Number

/** Erros por célula que a tela consegue dar sem o servidor (o servidor valida de novo ao salvar). */
export function cellErrors(table: Pick<TableDoc, 'kind' | 'columns' | 'rows'>): CellError[] {
  const errors: CellError[] = []
  const lookup = table.columns.map((c, i) => (c.role === ColumnRole.Lookup ? i : -1)).filter((i) => i >= 0)
  const upto = table.columns.findIndex((c) => c.role === ColumnRole.Upto)
  const seen = new Map<string, number>()
  let previous: number | null = null
  table.rows.forEach((row, r) => {
    table.columns.forEach((column, c) => {
      const cell = row[c] ?? ''
      if (cell === '') return
      if (isNumeric(column) && normalizeNumber(cell) === null) errors.push({ row: r, col: c, message: 'Número inválido.' })
      else if (column.kind === ColumnKind.Text && hasForbiddenChars(cell)) errors.push({ row: r, col: c, message: 'Aspas e caracteres de controle não são aceitos.' })
    })
    if (table.kind === TableKind.Exact) {
      const empty = lookup.find((c) => (row[c] ?? '') === '')
      if (empty !== undefined) {
        errors.push({ row: r, col: empty, message: 'Preencha a coluna Procurar por.' })
      } else if (lookup.length > 0) {
        const combination = lookup.map((c) => row[c]).join('\u0001')
        if (seen.has(combination)) errors.push({ row: r, col: lookup[0], message: `Combinação repetida (igual à linha ${(seen.get(combination) ?? 0) + 1}).` })
        else seen.set(combination, r)
      }
    } else if (upto >= 0) {
      const raw = row[upto] ?? ''
      const value = raw === '' ? null : normalizeNumber(raw)
      if (raw === '') {
        errors.push({ row: r, col: upto, message: 'Preencha a coluna Até.' })
      } else if (value !== null) {
        const number = Number(value)
        if (previous !== null && number <= previous) errors.push({ row: r, col: upto, message: 'A coluna Até precisa crescer a cada linha.' })
        previous = number
      }
    }
  })
  return errors
}

/** "Ordenar pela coluna Até" (CA 22): ordem numérica crescente; linha sem número vai para o fim. */
export function sortByUpto(table: Pick<TableDoc, 'columns' | 'rows'>): string[][] {
  const col = table.columns.findIndex((c) => c.role === ColumnRole.Upto)
  if (col < 0) return table.rows
  const value = (row: string[]) => {
    const n = normalizeNumber(row[col] ?? '')
    return n === null || n === '' ? Number.POSITIVE_INFINITY : Number(n)
  }
  return [...table.rows].sort((a, b) => value(a) - value(b))
}

/** Texto tabulado de planilha em matriz: linhas por quebra de linha, células por tabulação; aspas de exportação são retiradas. */
export function parseTabular(text: string): string[][] {
  const lines = text.replace(/\r\n?/g, '\n').split('\n')
  while (lines.length > 0 && lines[lines.length - 1].trim() === '') lines.pop()
  return lines.map((line) => line.split('\t').map((cell) => cell.trim().replace(/^"(.*)"$/s, '$1')))
}

/** A primeira linha é o cabeçalho quando casa com os rótulos das colunas (ignora caixa e acento). */
export function looksLikeHeader(first: string[] | undefined, columns: ColumnDoc[]): boolean {
  if (!first) return false
  const fold = (s: string) => s.normalize('NFD').replace(/[̀-ͯ]/g, '').trim().toLowerCase()
  const labels = new Set(columns.map((c) => fold(c.label)))
  return first.some((cell) => cell !== '' && labels.has(fold(cell)))
}

export interface PastePreview {
  rows: string[][]
  errors: CellError[]
  /** Colunas da planilha além das colunas da tabela (descartadas). */
  extraColumns: number
}

/**
 * Prévia do "Colar da planilha" (CA 23): colunas casadas pela ordem; número normalizado; item resolvido pelo código (`items`, código em minúsculas →
 * id; o chamador busca antes). Os erros são por célula e a gravação só vale com zero erro.
 */
export function previewPaste(matrix: string[][], table: Pick<TableDoc, 'kind' | 'columns'>, items: ReadonlyMap<string, string | null>): PastePreview {
  const rows = matrix.map((line) => table.columns.map((column, c) => {
    const cell = (line[c] ?? '').trim()
    if (cell === '') return ''
    if (column.kind === ColumnKind.Number) return normalizeNumber(cell) ?? cell
    if (column.kind === ColumnKind.Item) return items.get(cell.toLowerCase()) ?? cell
    return cell
  }))
  const errors: CellError[] = []
  rows.forEach((row, r) => table.columns.forEach((column, c) => {
    if (column.kind === ColumnKind.Item && row[c] !== '' && !items.get(matrix[r][c].trim().toLowerCase())) errors.push({ row: r, col: c, message: 'Item não encontrado pelo código.' })
  }))
  const itemErrors = new Set(errors.map((e) => `${e.row}:${e.col}`))
  for (const e of cellErrors({ kind: table.kind, columns: table.columns, rows })) {
    if (!itemErrors.has(`${e.row}:${e.col}`)) errors.push(e)
  }
  const width = matrix.reduce((max, line) => Math.max(max, line.length), 0)
  return { rows, errors: errors.sort((a, b) => a.row - b.row || a.col - b.col), extraColumns: Math.max(0, width - table.columns.length) }
}

// ---- Conflito de gravação: "Ver o que mudou" (CA 27) ----

export interface ChangeCount { added: number; removed: number; changed: number }
export interface WhatChanged { questions: ChangeCount; constants: ChangeCount; tables: ChangeCount }

function countChanges<T extends { id: string | null }>(before: readonly T[], after: readonly T[], strip: (x: T) => unknown): ChangeCount {
  const old = new Map(before.map((x) => [x.id, x]))
  const now = new Map(after.map((x) => [x.id, x]))
  let changed = 0
  for (const [id, item] of now) {
    const prior = old.get(id)
    if (prior && !sameJson(strip(prior), strip(item))) changed++
  }
  return { added: [...now.keys()].filter((id) => !old.has(id)).length, removed: [...old.keys()].filter((id) => !now.has(id)).length, changed }
}

/** O que a outra pessoa gravou: o que o servidor tem agora contra o que a tela abriu (perguntas, constantes técnicas e tabelas). */
export function whatChanged(opened: Draft, current: Draft): WhatChanged {
  return {
    questions: countChanges(opened.questions, current.questions, (q) => q),
    constants: countChanges(opened.constants, current.constants, ({ validatedAt: _a, validatedBy: _b, ...c }) => c),
    tables: countChanges(opened.tables, current.tables, ({ version: _v, ...t }) => t),
  }
}

export const changeText = (label: string, c: ChangeCount) => {
  const parts = [c.added ? `${c.added} incluída${c.added === 1 ? '' : 's'}` : '', c.changed ? `${c.changed} alterada${c.changed === 1 ? '' : 's'}` : '', c.removed ? `${c.removed} excluída${c.removed === 1 ? '' : 's'}` : ''].filter(Boolean)
  return `${label}: ${parts.length > 0 ? parts.join(', ') : 'sem mudança'}`
}

/** Erros do 422 no campo: o servidor devolve `questions[0].key`, `tables[1].rows[3].cells.valor` etc. */
export function fieldMessages(fields: Record<string, string[]>, prefix: string): Record<string, string> {
  const out: Record<string, string> = {}
  for (const [path, messages] of Object.entries(fields)) {
    if (path === prefix || path.startsWith(prefix + '.') || path.startsWith(prefix + '[')) out[path.slice(prefix.length).replace(/^\./, '')] = messages.join(' ')
  }
  return out
}

// ---- Identidade estável na tela (arrastar e listas) sem mandar campo extra ao servidor ----

const uids = new WeakMap<object, string>()

/** Identificador local do item na tela (o servidor só conhece o `id` estável); acompanha o item nas edições por {@link carry}. */
export function uidOf(item: object): string {
  let uid = uids.get(item)
  if (!uid) {
    uid = crypto.randomUUID()
    uids.set(item, uid)
  }
  return uid
}

/** Devolve `next` com o mesmo identificador local de `from` (edição de um item não troca a chave da lista). */
export function carry<T extends object>(from: object, next: T): T {
  uids.set(next, uidOf(from))
  return next
}

export interface TableServerErrors {
  /** Erros de célula (`linha:coluna`). */
  cells: Map<string, string>
  /** Os demais erros da tabela (nome, colunas, chave…), `campo → mensagem`. */
  other: Record<string, string>
}

/**
 * Erros do 422 por tabela da tela: o servidor numera só as tabelas enviadas (`tables[i]`), então `sentIndexes` leva o `i` de volta ao índice
 * da tabela no rascunho (CA 25: `tables[t].rows[r].cells.<coluna>`).
 */
export function serverTableErrors(fields: Record<string, string[]>, sentIndexes: readonly number[], tables: readonly Pick<TableDoc, 'columns'>[]): Map<number, TableServerErrors> {
  const out = new Map<number, TableServerErrors>()
  const slot = (index: number) => {
    let entry = out.get(index)
    if (!entry) out.set(index, (entry = { cells: new Map(), other: {} }))
    return entry
  }
  for (const [path, messages] of Object.entries(fields)) {
    const cell = /^tables\[(\d+)\]\.rows\[(\d+)\]\.cells\.(.+)$/.exec(path)
    const any = /^tables\[(\d+)\](?:\.(.+))?$/.exec(path)
    if (!any) continue
    const draftIndex = sentIndexes[Number(any[1])]
    if (draftIndex === undefined) continue
    if (cell) {
      const col = tables[draftIndex]?.columns.findIndex((c) => c.key === cell[3]) ?? -1
      if (col >= 0) slot(draftIndex).cells.set(`${cell[2]}:${col}`, messages.join(' '))
      else slot(draftIndex).other[`rows[${cell[2]}].${cell[3]}`] = messages.join(' ')
    } else {
      slot(draftIndex).other[any[2] ?? ''] = messages.join(' ')
    }
  }
  return out
}
