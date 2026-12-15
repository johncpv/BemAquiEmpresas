import { Plus, Trash2 } from 'lucide-react'
import { useMemo } from 'react'
import type { FieldSpec } from '@/api/generated/model'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { cn } from '@/lib/utils'
import { Field, NumberInput, btn, input } from './fields'
import { FormulaEditor } from './formula/FormulaEditor'
import { useRuleContext } from './rule-context'
import { type Params, type ScopeOption, SCOPE_KIND_LABEL } from './rules'

type Wire = Record<string, unknown> | undefined

const typeMatches = (want: ScopeOption['type'][] | undefined, option: ScopeOption) => !want || option.type === 'any' || want.includes(option.type)

/** Escolha de um valor do configurador, por busca, com "+ Criar…" no próprio campo (CA 21 e 22). */
export function ScopePicker({ value, onChange, types, label, ...aria }: {
  value: string | undefined
  onChange: (id: string | undefined) => void
  /** Só aparecem valores desses tipos (o resto não faz sentido no lugar). */
  types?: ScopeOption['type'][]
  label: string
  id?: string
  'aria-invalid'?: boolean
  'aria-describedby'?: string
}) {
  const ctx = useRuleContext()
  const options = useMemo(() => ctx.scope.filter((o) => typeMatches(types, o)), [ctx.scope, types])
  const selected = ctx.scope.find((o) => o.id === value)
  const toCombo = (o: ScopeOption): ComboOption => ({ id: o.id, label: o.label, hint: `${SCOPE_KIND_LABEL[o.kind]}${o.unit ? ` · ${o.unit}` : ''}` })
  const search = async (term: string) => options.filter((o) => `${o.label} ${o.key}`.toLowerCase().includes(term.toLowerCase())).map(toCombo)
  const key = ['cfg-scope', options.map((o) => `${o.id}${o.label}`).join('|')]
  return (
    <div className="space-y-1">
      <Combobox {...aria} aria-label={label} queryKey={key} search={search} selected={selected ? toCombo(selected) : value ? { id: value, label: '(valor removido)' } : null}
        value={value} placeholder="Escolher pergunta, constante ou cálculo" disabled={ctx.readOnly} onChange={(o) => onChange(o?.id)} />
      {ctx.readOnly ? null : (
        <p className="flex flex-wrap gap-x-3 text-xs">
          {(['calculation', 'constant', 'question'] as const).map((k) => (
            <button key={k} type="button" className="font-medium text-primary underline-offset-2 hover:underline"
              onClick={() => void ctx.create(k).then((created) => created && onChange(created.id))}>
              + Criar {k === 'calculation' ? 'cálculo' : k === 'constant' ? 'constante técnica' : 'pergunta'}
            </button>
          ))}
        </p>
      )}
    </div>
  )
}

/** Campo operando: um número digitado ou um valor do configurador escolhido (guardado pelo id estável). */
export function OperandInput({ value, onChange, label, optional, ...aria }: { value: unknown; onChange: (v: Wire) => void; label: string; optional?: boolean; id?: string; 'aria-invalid'?: boolean; 'aria-describedby'?: string }) {
  const ctx = useRuleContext()
  const wire = value as Wire
  const mode = wire && 'ref' in wire ? 'ref' : 'number'
  return (
    <div className="space-y-1">
      <div className="flex gap-1 text-xs" role="group" aria-label={`${label}: como informar`}>
        <button type="button" disabled={ctx.readOnly} aria-pressed={mode === 'number'} className={cn('rounded-md border px-2 py-0.5', mode === 'number' ? 'border-primary bg-primary-soft' : 'border-border')} onClick={() => onChange(undefined)}>Número</button>
        <button type="button" disabled={ctx.readOnly} aria-pressed={mode === 'ref'} className={cn('rounded-md border px-2 py-0.5', mode === 'ref' ? 'border-primary bg-primary-soft' : 'border-border')} onClick={() => onChange({ ref: '' })}>Valor do configurador</button>
      </div>
      {mode === 'ref'
        ? <ScopePicker {...aria} label={label} types={['number', 'any']} value={(wire?.ref as string) || undefined} onChange={(id) => onChange(id ? { ref: id } : { ref: '' })} />
        : <NumberInput {...aria} aria-label={label} disabled={ctx.readOnly} value={typeof wire?.number === 'number' ? wire.number : null} scale={4}
            onChange={(n) => onChange(n === null ? (optional ? undefined : undefined) : { number: n })} />}
    </div>
  )
}

/** Campo "valor" (comparação, caso, item): número, texto, sim/não, valor do configurador ou item do Estoque. */
export function ValueInput({ value, onChange, label, allow, optionsOf, ...aria }: {
  value: unknown
  onChange: (v: Wire) => void
  label: string
  allow: ('number' | 'text' | 'bool' | 'ref' | 'item')[]
  /** Opções da pergunta escolhida à esquerda: a direita vira a lista delas (CA 29). */
  optionsOf?: readonly { value: string; label: string }[]
  id?: string
  'aria-invalid'?: boolean
  'aria-describedby'?: string
}) {
  const ctx = useRuleContext()
  const wire = value as Wire
  const current = (wire ? Object.keys(wire)[0] : undefined) as 'number' | 'text' | 'bool' | 'ref' | 'item' | undefined
  const kind = current ?? allow[0]
  const NAMES = { number: 'Número', text: 'Texto', bool: 'Sim ou não', ref: 'Valor do configurador', item: 'Item do Estoque' } as const
  const selectedItem = kind === 'item' && wire?.item ? { id: String(wire.item), label: ctx.itemLabel(String(wire.item)) ?? 'Item' } : null
  return (
    <div className="space-y-1">
      {allow.length > 1 ? (
        <select aria-label={`${label}: tipo do valor`} disabled={ctx.readOnly} className={input} value={kind}
          onChange={(e) => { const k = e.target.value as keyof typeof NAMES; onChange(k === 'bool' ? { bool: true } : k === 'number' ? undefined : { [k]: k === 'text' ? '' : '' }) }}>
          {allow.map((k) => <option key={k} value={k}>{NAMES[k]}</option>)}
        </select>
      ) : null}
      {kind === 'number' ? <NumberInput {...aria} aria-label={label} disabled={ctx.readOnly} scale={4} value={typeof wire?.number === 'number' ? wire.number : null} onChange={(n) => onChange(n === null ? undefined : { number: n })} /> : null}
      {kind === 'text' && optionsOf && optionsOf.length > 0 ? (
        <select {...aria} aria-label={label} disabled={ctx.readOnly} className={input} value={String(wire?.text ?? '')} onChange={(e) => onChange({ text: e.target.value })}>
          <option value="">Escolher a opção</option>
          {optionsOf.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
        </select>
      ) : null}
      {kind === 'text' && !(optionsOf && optionsOf.length > 0) ? <input {...aria} aria-label={label} disabled={ctx.readOnly} className={input} maxLength={200} value={String(wire?.text ?? '')} onChange={(e) => onChange({ text: e.target.value })} /> : null}
      {kind === 'bool' ? (
        <select {...aria} aria-label={label} disabled={ctx.readOnly} className={input} value={wire?.bool === false ? 'no' : 'yes'} onChange={(e) => onChange({ bool: e.target.value === 'yes' })}>
          <option value="yes">Sim</option>
          <option value="no">Não</option>
        </select>
      ) : null}
      {kind === 'ref' ? <ScopePicker {...aria} label={label} value={(wire?.ref as string) || undefined} onChange={(id) => onChange({ ref: id ?? '' })} /> : null}
      {kind === 'item' ? (
        <Combobox {...aria} aria-label={label} queryKey={['cfg-items']} search={ctx.searchItems} selected={selectedItem} value={selectedItem?.id} disabled={ctx.readOnly}
          placeholder="Buscar o item pelo código ou nome" onChange={(o) => onChange(o ? { item: o.id } : undefined)} />
      ) : null}
    </div>
  )
}

interface FormProps {
  fields: readonly FieldSpec[]
  value: Params
  onChange: (value: Params) => void
  /** Erros do servidor por caminho dentro da regra (`terms[1]`, `cases[0].value`). */
  errors: Record<string, string>
  path?: string
  /** Lugar da regra ("item", "quantity"…): decide o que cada campo aceita. */
  site: string
  /** Tipo de tabela que o tipo de regra lê (CA 28): só as dele aparecem na lista. */
  tableKind?: 'Range' | 'Exact'
  /** O cálculo que está sendo editado: a análise da fórmula livre troca a fórmula gravada dele pelo texto (CFG-02d). */
  variableId?: string
}

const listAdd = (spec: FieldSpec, value: unknown[]) => [...value, spec.type === 'list' ? {} : spec.type === 'choice_list' ? spec.choices?.[0]?.value : undefined]

/**
 * Formulário de uma regra pronta, montado da descrição do tipo vinda de `rule-kinds` (CFG-02a, "Os tipos na tela"): cada tipo tem os campos, os padrões
 * e as dicas do servidor, e o erro aparece no campo. A fórmula é gerada no servidor.
 */
export function RuleForm({ fields, value, onChange, errors, path = '', site, tableKind, variableId }: FormProps) {
  const ctx = useRuleContext()
  const set = (name: string, v: unknown) => onChange({ ...value, [name]: v })
  const err = (name: string) => errors[path ? `${path}.${name}` : name]
  return (
    <div className="space-y-3">
      {fields.map((spec) => {
        const name = spec.name
        const error = err(name)
        const label = spec.required ? spec.label : `${spec.label} (opcional)`
        const hint = spec.hint ?? undefined
        switch (spec.type) {
          case 'number':
            return <Field key={name} label={label} error={error} hint={hint}>{(a) => <NumberInput {...a} disabled={ctx.readOnly} scale={spec.decimals ?? 4} value={typeof value[name] === 'number' ? (value[name] as number) : null} onChange={(n) => set(name, n ?? undefined)} />}</Field>
          case 'choice':
            return (
              <Field key={name} label={label} error={error} hint={hint}>
                {(a) => (
                  <select {...a} disabled={ctx.readOnly} className={input} value={String(value[name] ?? '')} onChange={(e) => set(name, e.target.value || undefined)}>
                    {spec.required && !spec.default ? <option value="">Escolher</option> : null}
                    {(spec.choices ?? []).map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
                  </select>
                )}
              </Field>
            )
          case 'operand':
            return <Field key={name} label={label} error={error} hint={hint}>{(a) => <OperandInput {...a} label={spec.label} optional={!spec.required} value={value[name]} onChange={(v) => set(name, v)} />}</Field>
          case 'reference':
            return <Field key={name} label={label} error={error} hint={hint}>{(a) => <ScopePicker {...a} label={spec.label} value={((value[name] as Wire)?.ref as string) || undefined} onChange={(id) => set(name, id ? { ref: id } : undefined)} />}</Field>
          case 'value': {
            const left = (value as Params).left as Wire
            const picked = left && 'ref' in left ? ctx.scope.find((o) => o.id === left.ref) : undefined
            const allow: ('number' | 'text' | 'bool' | 'ref' | 'item')[] = site === 'item' || site === 'product' ? ['item', 'number', 'text', 'bool', 'ref'] : ['number', 'text', 'bool', 'ref', 'item']
            const itemOnly = spec.name === 'item' || spec.name === 'otherwise' || (spec.name === 'value' && (site === 'item' || site === 'product'))
            return <Field key={name} label={label} error={error} hint={hint}>{(a) => <ValueInput {...a} label={spec.label} allow={itemOnly && (site === 'item' || site === 'product') ? ['item'] : allow} optionsOf={name === 'right' ? picked?.options : undefined} value={value[name]} onChange={(v) => set(name, v)} />}</Field>
          }
          case 'id':
            return (
              <Field key={name} label={label} error={error} hint={hint}>
                {(a) => (
                  <select {...a} disabled={ctx.readOnly} className={input} value={String(value[name] ?? '')} onChange={(e) => { const t = ctx.tables.find((x) => x.id === e.target.value); onChange({ ...value, [name]: e.target.value || undefined, column: undefined, ...(fields.some((f) => f.name === 'keys') ? { keys: (t?.columns ?? []).filter((c) => c.role === 'Lookup').map(() => undefined) } : {}) }) }}>
                    <option value="">Escolher a tabela</option>
                    {ctx.tables.filter((t) => t.id && (!tableKind || t.kind === tableKind)).map((t) => <option key={t.id} value={t.id!}>{t.name} ({t.kind === 'Range' ? 'por faixa' : 'exata'})</option>)}
                  </select>
                )}
              </Field>
            )
          case 'column': {
            const table = ctx.tables.find((t) => t.id === value.table)
            return (
              <Field key={name} label={label} error={error} hint={hint}>
                {(a) => (
                  <select {...a} disabled={ctx.readOnly || !table} className={input} value={String(value[name] ?? '')} onChange={(e) => set(name, e.target.value || undefined)}>
                    <option value="">{table ? 'Escolher a coluna' : 'Escolha a tabela antes'}</option>
                    {(table?.columns ?? []).filter((c) => c.role === 'Value' && columnAllowed(site, c.kind)).map((c) => <option key={c.key} value={c.key}>{c.label} ({c.key})</option>)}
                  </select>
                )}
              </Field>
            )
          }
          case 'formula':
            return ctx.formulas ? <Field key={name} label={label} error={error} hint={hint}>{(a) => <FormulaEditor {...a} label={spec.label} value={String(value[name] ?? '')} onChange={(text) => set(name, text)} expected={EXPECTED_BY_SITE[site]} variableId={variableId} services={ctx.formulas!} />}</Field>
              : <Field key={name} label={label} error={error} hint={hint}>{(a) => <textarea {...a} disabled={ctx.readOnly} rows={4} maxLength={1000} className={cn(input, 'font-mono')} value={String(value[name] ?? '')} onChange={(e) => set(name, e.target.value)} />}</Field>
          case 'operand_list':
          case 'choice_list': {
            const list = (Array.isArray(value[name]) ? value[name] : []) as unknown[]
            const tableKeys = name === 'keys' ? ctx.tables.find((t) => t.id === value.table)?.columns.filter((c) => c.role === 'Lookup') : undefined
            const lockedLength = tableKeys && tableKeys.length > 0 ? tableKeys.length : undefined
            return (
              <fieldset key={name} className="space-y-2" aria-describedby={error ? `${name}-err` : undefined}>
                <legend className="text-sm font-medium">{spec.label}</legend>
                {hint ? <p className="text-xs text-muted-foreground">{hint}</p> : null}
                {list.map((item, i) => (
                  <div key={i} className="flex items-start gap-2">
                    <div className="min-w-0 flex-1">
                      {spec.type === 'choice_list' ? (
                        <select aria-label={`${spec.label} ${i + 1}`} disabled={ctx.readOnly} className={input} value={String(item ?? '')} onChange={(e) => set(name, list.map((x, j) => (j === i ? e.target.value : x)))}>
                          {(spec.choices ?? []).map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
                        </select>
                      ) : name === 'keys' ? (
                        <Field label={tableKeys?.[i] ? `Procurar por ${tableKeys[i].label}` : `${spec.label} ${i + 1}`} error={errors[`${path ? path + '.' : ''}${name}[${i}]`]}>
                          {(a) => <ScopePicker {...a} label={`${spec.label} ${i + 1}`} types={tableKeys?.[i]?.kind === 'Text' ? ['text'] : ['number']} value={((item as Wire)?.ref as string) || undefined} onChange={(id) => set(name, list.map((x, j) => (j === i ? (id ? { ref: id } : undefined) : x)))} />}
                        </Field>
                      ) : (
                        <Field label={tableKeys?.[i] ? `Procurar por ${tableKeys[i].label}` : `${spec.label} ${i + 1}`} error={errors[`${path ? path + '.' : ''}${name}[${i}]`]}>
                          {(a) => <OperandInput {...a} label={`${spec.label} ${i + 1}`} value={item} onChange={(v) => set(name, list.map((x, j) => (j === i ? v : x)))} />}
                        </Field>
                      )}
                    </div>
                    {!ctx.readOnly && !lockedLength && list.length > (spec.minItems ?? 0) ? (
                      <button type="button" className={btn} aria-label={`Remover ${spec.label} ${i + 1}`} onClick={() => set(name, list.filter((_, j) => j !== i))}><Trash2 aria-hidden="true" className="size-4" /></button>
                    ) : null}
                  </div>
                ))}
                {!ctx.readOnly && !lockedLength && list.length < (spec.maxItems ?? 99) ? (
                  <button type="button" className={btn} onClick={() => set(name, listAdd(spec, list))}><Plus aria-hidden="true" className="mr-1 inline size-4" />Adicionar</button>
                ) : null}
                {error ? <p id={`${name}-err`} role="alert" className="text-xs text-crit-ink">{error}</p> : null}
              </fieldset>
            )
          }
          case 'list': {
            const list = (Array.isArray(value[name]) ? value[name] : []) as Params[]
            return (
              <fieldset key={name} className="space-y-2">
                <legend className="text-sm font-medium">{spec.label}</legend>
                {list.map((item, i) => (
                  <div key={i} className="space-y-2 rounded-md border border-border p-2">
                    <div className="flex items-center justify-between text-xs font-semibold"><span>{name === 'cases' ? `Caso ${i + 1}` : name === 'pairs' ? `Resposta ${i + 1}` : `Condição ${i + 1}`}</span>
                      {!ctx.readOnly && list.length > (spec.minItems ?? 0) ? <button type="button" className="text-crit-ink" onClick={() => set(name, list.filter((_, j) => j !== i))}>Remover</button> : null}
                    </div>
                    <RuleForm fields={spec.fields ?? []} value={item} errors={errors} tableKind={tableKind} path={`${path ? path + '.' : ''}${name}[${i}]`} site={site}
                      onChange={(next) => set(name, list.map((x, j) => (j === i ? next : x)))} />
                  </div>
                ))}
                {!ctx.readOnly && list.length < (spec.maxItems ?? 99) ? <button type="button" className={btn} onClick={() => set(name, [...list, defaultsOf(spec)])}><Plus aria-hidden="true" className="mr-1 inline size-4" />Adicionar</button> : null}
                {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
              </fieldset>
            )
          }
          default:
            return null
        }
      })}
    </div>
  )
}

/** O tipo que cada lugar exige da fórmula (o servidor confere na análise); o cálculo aceita qualquer tipo. */
const EXPECTED_BY_SITE: Record<string, string | undefined> = { quantity: 'Number', condition: 'Logical', check: 'Logical', item: 'Item', product: 'Item' }

/** Coluna de resultado que o lugar aceita (CA 28): Item no Produto e em "Qual item"; número na quantidade; número ou texto no cálculo. */
function columnAllowed(site: string, kind: string) {
  if (site === 'item' || site === 'product') return kind === 'Item'
  if (site === 'quantity') return kind === 'Number'
  return kind !== 'Item'
}

function defaultsOf(spec: FieldSpec): Params {
  const out: Params = {}
  for (const f of spec.fields ?? []) if (f.type === 'choice' && f.default) out[f.name] = f.default
  return out
}
