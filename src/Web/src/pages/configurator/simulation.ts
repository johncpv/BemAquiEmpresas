import type { ConfiguratorItemChoice, ExpectedLineDoc, QuestionDoc, ScenarioAnswerDoc, ScenarioDoc, SimComparison, SimLine, SimulationView } from '@/api/generated/model'
import { QuestionKind } from '@/api/generated/model'
import { parseBrDecimal } from '@/lib/decimal'
import { normalizeNumber, parseTabular, plural } from './configurator'

/** Atraso depois da última tecla antes de recalcular (CFG-02b CA 4). */
export const DEBOUNCE_MS = 400
export const MAX_SCENARIOS = 100
export const MAX_EXPECTED_LINES = 500
const QUANTITY_DECIMALS = 4

/** Respostas como a pessoa as digita: número em texto brasileiro, opção, "true"/"false" ou vazio (sem resposta). */
export type AnswerDraft = Record<string, string>

/** Número invariável do documento ("1000.5") para o texto do campo ("1000,5"). */
export const toField = (invariant: string | null | undefined) => (invariant ?? '').replace('.', ',')

/** Valores iniciais da pergunta (o mais provável já preenchido, CA 1). */
export function initialAnswers(questions: readonly QuestionDoc[]): AnswerDraft {
  const answers: AnswerDraft = {}
  for (const q of questions) answers[q.key] = q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal ? toField(q.defaultValue) : q.defaultValue ?? ''
  return answers
}

/** As respostas de um cenário no formato dos campos; as que não têm mais pergunta são contadas (CA 16), não aplicadas. */
export function answersFromScenario(questions: readonly QuestionDoc[], scenario: Pick<ScenarioDoc, 'answers'>): { answers: AnswerDraft; ignored: number } {
  const byKey = new Map(questions.map((q) => [q.key, q]))
  const answers: AnswerDraft = Object.fromEntries(questions.map((q) => [q.key, '']))
  let ignored = 0
  for (const a of scenario.answers ?? []) {
    const q = byKey.get(a.key)
    if (!q) ignored++
    else answers[a.key] = q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal ? toField(a.value) : a.value
  }
  return { answers, ignored }
}

export interface BuiltAnswers {
  /** O corpo da simulação: só o que foi respondido, em número, texto ou verdadeiro/falso. */
  body: Record<string, number | string | boolean>
  /** Erro por chave da pergunta; com algum erro, a simulação não é chamada (CA 4). */
  errors: Record<string, string>
}

const numberText = (n: string) => (n.startsWith('.') ? '0' + n : n)

/** Confere as respostas antes de chamar o servidor (obrigatória, tipo, mínimo, máximo e opção); o servidor confere de novo. */
export function buildAnswers(questions: readonly QuestionDoc[], answers: AnswerDraft): BuiltAnswers {
  const body: Record<string, number | string | boolean> = {}
  const errors: Record<string, string> = {}
  for (const q of questions) {
    const text = (answers[q.key] ?? '').trim()
    if (text === '') {
      if (q.isRequired) errors[q.key] = q.kind === QuestionKind.Option ? 'Escolha uma opção.' : q.kind === QuestionKind.Boolean ? 'Responda sim ou não.' : 'Informe um valor.'
      continue
    }
    if (q.kind === QuestionKind.Boolean) {
      body[q.key] = text === 'true'
    } else if (q.kind === QuestionKind.Option) {
      if (!(q.options ?? []).some((o) => o.value === text)) errors[q.key] = 'Escolha uma das opções.'
      else body[q.key] = text
    } else {
      const parsed = parseBrDecimal(text, 6)
      if (parsed === null) {
        errors[q.key] = 'Número inválido.'
        continue
      }
      const value = Number(parsed)
      if (q.kind === QuestionKind.Integer && !Number.isInteger(value)) errors[q.key] = 'Informe um número inteiro.'
      else if (q.min !== null && q.min !== undefined && value < q.min) errors[q.key] = `O valor mínimo é ${formatNumber(q.min)}.`
      else if (q.max !== null && q.max !== undefined && value > q.max) errors[q.key] = `O valor máximo é ${formatNumber(q.max)}.`
      else body[q.key] = value
    }
  }
  return { body, errors }
}

/** O que o "Salvar estas respostas" guarda: só o que foi respondido, em texto invariável (número com ponto). */
export function toScenarioAnswers(questions: readonly QuestionDoc[], answers: AnswerDraft): ScenarioAnswerDoc[] {
  const list: ScenarioAnswerDoc[] = []
  for (const q of questions) {
    const text = (answers[q.key] ?? '').trim()
    if (text === '') continue
    if (q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal) {
      const normalized = normalizeNumber(text)
      if (normalized) list.push({ key: q.key, value: numberText(normalized) })
    } else {
      list.push({ key: q.key, value: text })
    }
  }
  return list
}

// ---- formatação ----

const numberFormat = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 6 })
const quantityFormat = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: QUANTITY_DECIMALS })
export const formatNumber = (n: number) => numberFormat.format(n)
export const formatQuantity = (n: number | null | undefined) => (n === null || n === undefined ? '—' : quantityFormat.format(n))

/** Valor do motor em texto invariável ("1850.5"): número vira o formato brasileiro; o resto fica como está. */
export function formatValue(text: string): string {
  return /^-?\d+(\.\d+)?$/.test(text) ? numberFormat.format(Number(text)) : text
}

// ---- copiar a lista (S-9) ----

/** Célula que a planilha leria como fórmula (começa com =, +, -, @ ou aspas) ganha apóstrofo na frente; tabulação e quebra viram espaço. */
export function neutralizeCell(cell: string): string {
  const clean = cell.replace(/[\t\r\n]+/g, ' ')
  return /^[=+\-@"]/.test(clean) ? `'${clean}` : clean
}

/** Código, nome, quantidade e unidade, uma linha por item, em texto tabulado; a linha sem item ou sem quantidade (pendência) fica de fora. */
export function copyListText(lines: readonly SimLine[]): string {
  return lines
    .filter((l) => l.item && l.quantity !== null && l.quantity !== undefined)
    .map((l) => [l.item!.code, l.item!.name, formatQuantity(l.quantity), l.item!.unitCode].map(neutralizeCell).join('\t'))
    .join('\n')
}

// ---- lista esperada colada (CA 17) ----

export interface ExpectedRow {
  line: number
  code: string
  /** Quantidade invariável com até 4 casas ("2.5"), ou vazio quando inválida. */
  quantity: string
  item: ConfiguratorItemChoice | null
  errors: string[]
}

const isQuantity = (text: string) => parseBrDecimal(text, QUANTITY_DECIMALS) !== null

/** A primeira linha é cabeçalho quando a segunda coluna dela não é número e alguma linha seguinte tem número. */
export function hasExpectedHeader(matrix: string[][]): boolean {
  const [first, ...rest] = matrix
  if (!first || first.length < 2 || isQuantity(first[1] ?? '')) return false
  return rest.length === 0 || rest.some((r) => isQuantity(r[1] ?? ''))
}

/** Códigos distintos (como digitados) para a busca em lote do servidor. */
export const expectedCodes = (matrix: string[][]): string[] => [...new Set(matrix.map((r) => (r[0] ?? '').trim()).filter((c) => c !== ''))]

/**
 * Prévia da lista esperada colada (duas colunas: código e quantidade, vírgula ou ponto): erro por linha para código vazio ou que não existe entre os
 * itens (`resolved`: código em minúsculas → item), quantidade inválida ou com mais de 4 casas, e código repetido. Sem erro, `rows` vira o que o cenário guarda.
 */
export function previewExpected(matrix: string[][], resolved: ReadonlyMap<string, ConfiguratorItemChoice | null>): { rows: ExpectedRow[]; errorCount: number; tooMany: boolean } {
  const seen = new Map<string, number>()
  const rows = matrix.map((cells, index): ExpectedRow => {
    const code = (cells[0] ?? '').trim()
    const raw = (cells[1] ?? '').trim()
    const errors: string[] = []
    const item = code === '' ? null : resolved.get(code.toLowerCase()) ?? null
    if (code === '') errors.push('Informe o código do item.')
    else if (resolved.size > 0 && !item) errors.push('Código não encontrado entre os itens ativos.')
    let quantity = ''
    if (raw === '') {
      errors.push('Informe a quantidade.')
    } else {
      const parsed = parseBrDecimal(raw, QUANTITY_DECIMALS)
      const exact = parseBrDecimal(raw, QUANTITY_DECIMALS + 2)
      if (parsed === null || raw.startsWith('-')) errors.push('Quantidade inválida.')
      else if (exact !== null && Number(exact) !== Number(parsed)) errors.push(`Quantidade com mais de ${QUANTITY_DECIMALS} casas decimais.`)
      else quantity = numberText(normalizeNumber(parsed) ?? parsed)
    }
    if (code !== '') {
      const key = code.toLowerCase()
      if (seen.has(key)) errors.push(`Código repetido (igual à linha ${(seen.get(key) ?? 0) + 1}).`)
      else seen.set(key, index)
    }
    return { line: index + 1, code, quantity, item, errors }
  })
  return { rows, errorCount: rows.filter((r) => r.errors.length > 0).length, tooMany: rows.length > MAX_EXPECTED_LINES }
}

export const parseExpectedText = (text: string): string[][] => {
  const matrix = parseTabular(text)
  return hasExpectedHeader(matrix) ? matrix.slice(1) : matrix
}

export const toExpectedLines = (rows: readonly ExpectedRow[]): ExpectedLineDoc[] => rows.map((r) => ({ itemId: r.item!.id, quantity: Number(r.quantity) }))

// ---- comparação e execução de todos (CA 18 e 19) ----

export const SITUATION_LABEL: Record<string, string> = {
  Equal: 'Igual', QuantityDifferent: 'Quantidade diferente', MissingInCalculated: 'Falta no calculado', ExtraInCalculated: 'Sobra no calculado', Pending: 'Pendência',
}

/** "41 de 43 linhas iguais". */
export const comparisonSummary = (c: Pick<SimComparison, 'equalRows' | 'totalRows'>) => `${c.equalRows} de ${c.totalRows} ${c.totalRows === 1 ? 'linha igual' : 'linhas iguais'}`

export type RunOutcome = { kind: 'done'; status: 'Equal' | 'Different' | 'Pending' | 'NoExpected'; differences: number; hasPending: boolean } | { kind: 'invalid'; message: string } | { kind: 'failed'; message: string }

/** Situação de um cenário na lista do "Rodar todos" (CA 19). */
export function outcomeLabel(outcome: RunOutcome): string {
  if (outcome.kind === 'invalid') return 'Respostas inválidas'
  if (outcome.kind === 'failed') return 'Não rodou'
  if (outcome.status === 'Equal') return 'Igual ao esperado'
  if (outcome.status === 'Different') return plural(outcome.differences, 'diferença', 'diferenças')
  if (outcome.status === 'NoExpected') return outcome.hasPending ? 'Com pendência' : 'Sem lista esperada'
  return 'Com pendência'
}

export function outcomeOf(view: SimulationView): RunOutcome {
  const c = view.comparison
  const status = (c?.status ?? 'NoExpected') as 'Equal' | 'Different' | 'Pending' | 'NoExpected'
  return { kind: 'done', status, differences: (c?.differentRows ?? 0) + (c?.pendingRows ?? 0), hasPending: view.pendings.length > 0 }
}

/** Resumo para o roteiro e para a confirmação de liberar: "12 de 15 cenários iguais ao esperado" ou, antes de rodar, só a contagem. */
export function scenariosSummary(total: number, outcomes: ReadonlyMap<string, RunOutcome> | null): string {
  if (total === 0) return 'nenhum cenário'
  if (!outcomes || outcomes.size === 0) return plural(total, 'cenário', 'cenários')
  const equal = [...outcomes.values()].filter((o) => o.kind === 'done' && o.status === 'Equal').length
  return `${equal} de ${total} ${total === 1 ? 'cenário igual ao esperado' : 'cenários iguais ao esperado'}`
}

/** "3 de 15 cenários com diferença" para a confirmação de liberar (CA 20); sem rodada, diz que ainda não rodou. */
export function releaseNote(total: number, outcomes: ReadonlyMap<string, RunOutcome> | null): string | null {
  if (total === 0) return null
  if (!outcomes || outcomes.size === 0) return `${plural(total, 'cenário', 'cenários')} ainda não rodados nesta tela. Use "Rodar todos" no Simular para conferir antes de liberar.`
  const different = [...outcomes.values()].filter((o) => o.kind !== 'done' || o.status === 'Different' || o.status === 'Pending').length
  return `${different} de ${total} ${total === 1 ? 'cenário com diferença' : 'cenários com diferença'}.`
}

/** Frase lida pelo leitor de tela quando o resultado chega (CA 14): "Resultado: produto X, 18 itens, 1 pendência". */
export function resultSummary(view: SimulationView): string {
  const product = view.product?.item ? `produto ${view.product.item.code}` : 'sem produto definido'
  return `Resultado: ${product}, ${plural(view.lines.length, 'item', 'itens')}, ${view.pendings.length === 0 ? 'sem pendência' : plural(view.pendings.length, 'pendência', 'pendências')}`
}
