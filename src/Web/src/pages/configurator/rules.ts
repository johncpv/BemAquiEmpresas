import type { ConstantDoc, FieldSpec, QuestionDoc, RuleKindDescription, RuleKindsDescription, RuleSiteDescription, TableDoc, VariableDoc } from '@/api/generated/model'

/** Campos de uma regra pronta como a tela os guarda; vai ao servidor como `ruleParams` (CFG-02a CA 1). */
export type Params = Record<string, unknown>
export type Site = 'calculation' | 'quantity' | 'item' | 'product' | 'condition' | 'check'

/** Pergunta, constante técnica ou cálculo que uma regra pode usar, escolhido por rótulo e guardado pelo id estável. */
export interface ScopeOption {
  id: string
  kind: 'question' | 'constant' | 'calculation'
  key: string
  label: string
  unit?: string | null
  type: 'number' | 'text' | 'logical' | 'item' | 'any'
  options?: readonly { value: string; label: string }[]
}

export const SCOPE_KIND_LABEL: Record<ScopeOption['kind'], string> = { question: 'Pergunta', constant: 'Constante técnica', calculation: 'Cálculo' }

const RESULT_TYPE: Record<string, ScopeOption['type']> = { Number: 'number', Text: 'text', Logical: 'logical', Item: 'item', Any: 'any' }

/** Os valores do configurador que as regras enxergam. Só entra o que já tem id (o que foi gravado ao menos uma vez). */
export function scopeOptions(questions: readonly QuestionDoc[], constants: readonly ConstantDoc[], variables: readonly VariableDoc[]): ScopeOption[] {
  const out: ScopeOption[] = []
  for (const q of questions) {
    if (!q.id) continue
    const type = q.kind === 'Option' ? 'text' : q.kind === 'Boolean' ? 'logical' : 'number'
    out.push({ id: q.id, kind: 'question', key: q.key, label: q.label || q.key, unit: q.unitLabel, type, options: q.options ?? undefined })
  }
  for (const c of constants) if (c.id) out.push({ id: c.id, kind: 'constant', key: c.key, label: c.label || c.key, unit: c.unitLabel, type: 'number' })
  for (const v of variables) if (v.id) out.push({ id: v.id, kind: 'calculation', key: v.key ?? '', label: v.label || v.key || '', unit: v.unitLabel, type: RESULT_TYPE[v.resultType ?? 'Any'] ?? 'any' })
  return out
}

export function kindsFor(kinds: RuleKindsDescription | undefined, site: Site): RuleKindDescription[] {
  return kinds?.sites.find((s: RuleSiteDescription) => s.site === site)?.kinds ?? []
}

/** Valor inicial de cada campo: o padrão da descrição, listas com o mínimo de linhas, o resto vazio. */
export function defaultParams(fields: readonly FieldSpec[]): Params {
  const params: Params = {}
  for (const f of fields) {
    if (f.type === 'choice' && f.default) params[f.name] = f.default
    else if (f.type === 'number' && f.default && f.required) params[f.name] = Number(f.default)
    else if (f.type === 'list') params[f.name] = Array.from({ length: f.minItems ?? 0 }, () => defaultParams(f.fields ?? []))
    else if (f.type === 'operand_list' || f.type === 'choice_list') params[f.name] = Array.from({ length: f.minItems ?? 0 }, () => (f.type === 'choice_list' ? f.choices?.[0]?.value : undefined))
  }
  return params
}

const isEmpty = (v: unknown) => v === undefined || v === null || v === ''

/** Tira o que está vazio e o que o tipo não pede, para o servidor receber só o que a pessoa escolheu. */
export function cleanParams(fields: readonly FieldSpec[], params: Params): Params {
  const out: Params = {}
  for (const f of fields) {
    const v = params[f.name]
    if (isEmpty(v)) continue
    if (f.type === 'list' && Array.isArray(v)) out[f.name] = v.map((item) => cleanParams(f.fields ?? [], item as Params))
    else if (Array.isArray(v)) out[f.name] = v.map((x) => (isEmpty(x) ? null : x))
    else out[f.name] = v
  }
  return out
}

const num = (n: number) => String(n).replace(".", ",")

export interface PhraseContext {
  scope: readonly ScopeOption[]
  tables: readonly Pick<TableDoc, 'id' | 'name' | 'columns'>[]
  itemName: (id: string) => string
}

type Value = Record<string, unknown> | undefined

/** Um valor do formulário em texto: número, texto, sim/não, o rótulo da pergunta, constante ou cálculo, ou o item. */
export function valueText(v: unknown, ctx: PhraseContext): string {
  const o = v as Value
  if (!o || typeof o !== 'object') return '…'
  if ('number' in o && typeof o.number === 'number') return num(o.number)
  if ('text' in o) return String(o.text)
  if ('bool' in o) return o.bool ? 'sim' : 'não'
  if ('ref' in o) return ctx.scope.find((s) => s.id === o.ref)?.label ?? '(valor removido)'
  if ('item' in o) return ctx.itemName(String(o.item))
  return '…'
}

const OP_TEXT: Record<string, string> = { eq: '=', ne: '≠', lt: '<', le: '≤', gt: '>', ge: '≥' }
const MATH_TEXT: Record<string, string> = { add: '+', subtract: '−', multiply: '×', divide: '÷' }

const conditionsText = (conds: unknown, link: unknown, ctx: PhraseContext) => {
  const list = Array.isArray(conds) ? conds : []
  const parts = list.map((c) => {
    const r = c as Params
    return `${valueText(r.left, ctx)} ${OP_TEXT[String(r.op)] ?? '?'} ${valueText(r.right, ctx)}`
  })
  return parts.join(link === 'any' ? ' ou ' : ' e ')
}

const orDefault = (v: unknown, fallback: string, ctx: PhraseContext) => (isEmpty(v) ? fallback : valueText(v, ctx))

/** A frase da regra enquanto o formulário é preenchido (CA 26). Depois de salvar, a frase que vale é a do servidor. */
export function phraseOf(kind: string, p: Params, ctx: PhraseContext): string {
  const v = (name: string) => valueText(p[name], ctx)
  switch (kind) {
    case 'Always': return 'sempre'
    case 'FixedItem': return v('item')
    case 'Fixed': return isEmpty(p.quantity) ? '…' : num(Number(p.quantity))
    case 'PerUnit': return `${isEmpty(p.multiplier) ? '1' : num(Number(p.multiplier))} por ${v('base')}`
    case 'SimpleMath': {
      const terms = ((p.terms as unknown[]) ?? []).map((t) => valueText(t, ctx))
      const ops = ((p.operators as string[]) ?? []).map((o) => MATH_TEXT[o] ?? '?')
      const group = p.group
      if (terms.length === 3 && group === 'first_two') return `(${terms[0]} ${ops[0]} ${terms[1]}) ${ops[1]} ${terms[2]}`
      if (terms.length === 3 && group === 'last_two') return `${terms[0]} ${ops[0]} (${terms[1]} ${ops[1]} ${terms[2]})`
      return terms.map((t, i) => (i === 0 ? t : `${ops[i - 1] ?? '?'} ${t}`)).join(' ')
    }
    case 'LengthWithAllowance': {
      const margin = orDefault(p.margin, '0', ctx)
      return `(${v('measure')} + ${orDefault(p.allowance, '0', ctx)}) × ${orDefault(p.multiplier, '1', ctx)}${margin === '0' ? '' : `, com ${margin}% de margem`}`
    }
    case 'PiecesPerLength': return `peças de ${v('size')} para cobrir ${v('length')}, em ${orDefault(p.lines, '1', ctx)} linha(s)${orDefault(p.extras, '0', ctx) === '0' ? '' : `, mais ${orDefault(p.extras, '0', ctx)} extra(s)`}`
    case 'Area': return `${v('width')} × ${v('height')}${orDefault(p.quantity, '1', ctx) === '1' ? '' : ` × ${orDefault(p.quantity, '1', ctx)}`}${orDefault(p.loss, '0', ctx) === '0' ? '' : `, com ${orDefault(p.loss, '0', ctx)}% de perda`}`
    case 'BasePlusFactor': return `${v('fixed')} + ${v('factor')} × ${v('measure')}`
    case 'MaxMin': return `${p.mode === 'min' ? 'o menor' : 'o maior'} entre ${((p.values as unknown[]) ?? []).map((x) => valueText(x, ctx)).join(', ')}`
    case 'PickByRange': return `da tabela ${tableName(p, ctx)}, coluna ${String(p.column ?? '…')}, pelo valor de ${v('value')}`
    case 'PickByCombination': return `da tabela ${tableName(p, ctx)}, coluna ${String(p.column ?? '…')}, por ${((p.keys as unknown[]) ?? []).map((x) => valueText(x, ctx)).join(' e ')}`
    case 'ValueByCondition':
    case 'ItemByCondition': {
      const cases = ((p.cases as Params[]) ?? []).map((c) => `${valueText(c.value, ctx)} quando ${conditionsText(c.conditions, c.link, ctx)}`)
      return [...cases, `senão ${v('otherwise')}`].join('; ')
    }
    case 'InformedOrSuggested': return `${v('question')} informada, ou a sugerida: ${v('suggestion')}`
    case 'OnlyWhen': return `só quando ${conditionsText(p.conditions, p.link, ctx)}`
    case 'AtLeastTimes': return `${v('a')} é pelo menos ${v('times')} vezes ${v('b')}`
    case 'WithinRange': return `${v('value')} fica entre ${isEmpty(p.min) ? 'sem mínimo' : v('min')} e ${isEmpty(p.max) ? 'sem máximo' : v('max')}`
    case 'ForbiddenCombination': return 'não pode ' + ((p.pairs as Params[]) ?? []).map((x) => `${valueText(x.question, ctx)} = ${valueText(x.value, ctx)}`).join(' com ')
    case 'Free': return String(p.formula ?? '')
    default: return kind
  }
}

function tableName(p: Params, ctx: PhraseContext) {
  return ctx.tables.find((t) => t.id === p.table)?.name ?? '…'
}

/** Chave sugerida do rótulo de um cálculo, sem repetir as que existem. */
export { suggestKey, uniqueKey } from './configurator'
