import { useState } from 'react'
import type { LineDoc, ProductRuleDoc, RuleInsights, RuleKindsDescription, RulePartDoc } from '@/api/generated/model'
import { EmptyState } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { LIMITS } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, NumberInput, btn, btnPrimary, input } from './fields'
import { RuleBlock } from './RuleBlock'
import { type RuleValue, emptyRule, ruleErrors } from './rule-value'
import { useRuleContext } from './rule-context'
import { EditDialog, IssueList, RowActions, RuleChips } from './RulesCommon'
import { type Params, cleanParams, kindsFor } from './rules'

const toValue = (part: RulePartDoc | ProductRuleDoc | null | undefined): RuleValue | null => (part?.ruleKind ? { ruleKind: part.ruleKind, ruleKindVersion: part.ruleKindVersion ?? null, ruleParams: (part.ruleParams ?? {}) as Params } : null)

function asPart(value: RuleValue, kinds: RuleKindsDescription | undefined, site: 'item' | 'quantity' | 'condition' | 'product'): RulePartDoc {
  const kind = kindsFor(kinds, site).find((k) => k.kind === value.ruleKind)
  return { ruleKind: value.ruleKind, ruleKindVersion: value.ruleKindVersion ?? null, ruleParams: kind ? cleanParams(kind.fields, value.ruleParams) : value.ruleParams }
}

/** "Produto deste configurador" (CA 32): um item fixo, "Item conforme a condição", faixa, combinação ou fórmula livre. */
export function ProductBlock({ product, onChange, kinds, readOnly, serverErrors }: { product: ProductRuleDoc | null; onChange: (p: ProductRuleDoc | null) => void; kinds: RuleKindsDescription | undefined; readOnly: boolean; serverErrors: Record<string, string[]> }) {
  const options = kindsFor(kinds, 'product')
  const [editing, setEditing] = useState(false)
  const [value, setValue] = useState<RuleValue>(() => toValue(product) ?? emptyRule(options.find((k) => k.kind === 'FixedItem') ?? options[0]))
  const ctx = useRuleContext()
  return (
    <section aria-label="Produto deste configurador" className="space-y-2 rounded-md border border-border bg-card p-3">
      <div className="flex items-start justify-between gap-2">
        <div>
          <h2 className="text-base font-semibold">Produto deste configurador</h2>
          <p className="text-sm text-muted-foreground">{product ? product.phrase ?? options.find((k) => k.kind === product.ruleKind)?.name : 'Qual item acabado o memorial resulta. Comece por aqui.'}</p>
          {product ? <RuleChips rule={product} /> : null}
          <IssueList issues={product?.issues} />
        </div>
        {readOnly ? null : <button type="button" className={product ? btn : btnPrimary} onClick={() => setEditing(true)}>{product ? 'Editar o Produto' : 'Definir o Produto'}</button>}
      </div>
      {editing ? (
        <EditDialog title="Produto deste configurador" onCancel={() => setEditing(false)} onSave={() => {
          if (!value.ruleKind) return
          onChange({ ...(product ?? {}), id: product?.id ?? null, ...asPart(value, kinds, 'product') })
          setEditing(false)
        }}>
          <RuleBlock title="Qual item" site="product" kinds={options} value={value} onChange={setValue} errors={ruleErrors(serverErrors, 'productRule')} currentFormula={product?.formula} />
        </EditDialog>
      ) : null}
      {ctx.readOnly ? null : null}
    </section>
  )
}

const itemRule = (kinds: RuleKindsDescription | undefined) => emptyRule(kindsFor(kinds, 'item').find((k) => k.kind === 'FixedItem') ?? kindsFor(kinds, 'item')[0])
const quantityRule = (kinds: RuleKindsDescription | undefined) => emptyRule(kindsFor(kinds, 'quantity').find((k) => k.kind === 'Fixed') ?? kindsFor(kinds, 'quantity')[0])
const whenRule = (kinds: RuleKindsDescription | undefined) => emptyRule(kindsFor(kinds, 'condition').find((k) => k.kind === 'Always') ?? kindsFor(kinds, 'condition')[0])

/** Formulário da regra de material: os três blocos (Qual item, Quanto, Quando entra), grupo, unidade, perda % e observação (CA 33). */
export function LineDialog({ initial, kinds, groups, onSave, onCancel, serverErrors, prefix }: {
  initial: LineDoc | null
  kinds: RuleKindsDescription | undefined
  groups: readonly string[]
  onSave: (line: LineDoc) => void
  onCancel: () => void
  serverErrors: Record<string, string[]>
  prefix: string
}) {
  const ctx = useRuleContext()
  const [item, setItem] = useState<RuleValue>(() => toValue(initial?.item) ?? itemRule(kinds))
  const [quantity, setQuantity] = useState<RuleValue>(() => toValue(initial?.quantity) ?? quantityRule(kinds))
  const [when, setWhen] = useState<RuleValue>(() => toValue(initial?.when) ?? whenRule(kinds))
  const [group, setGroup] = useState(initial?.groupName ?? '')
  const [unit, setUnit] = useState(initial?.unitId ?? '')
  const [scrap, setScrap] = useState<number | null>(initial?.scrapPct ?? null)
  const [scrapConstant, setScrapConstant] = useState(initial?.scrapConstantId ?? '')
  const [notes, setNotes] = useState(initial?.notes ?? '')
  const [error, setError] = useState('')
  const nonFixed = item.ruleKind !== 'FixedItem'
  const submit = () => {
    if (!item.ruleKind || !quantity.ruleKind) return setError('Escolha o tipo de regra do item e da quantidade.')
    onSave({
      ...(initial ?? {}), id: initial?.id ?? null, groupName: group.trim() || null, unitId: unit || null, scrapPct: scrapConstant ? null : scrap, scrapConstantId: scrapConstant || null, notes: notes.trim() || null,
      item: asPart(item, kinds, 'item'), quantity: asPart(quantity, kinds, 'quantity'), when: when.ruleKind === 'Always' ? null : asPart(when, kinds, 'condition'),
    })
  }
  const constants = ctx.scope.filter((s) => s.kind === 'constant')
  return (
    <EditDialog title={initial ? 'Regra de material' : 'Nova regra de material'} onSave={submit} onCancel={onCancel} error={error}>
      <RuleBlock title="Qual item" site="item" kinds={kindsFor(kinds, 'item')} value={item} onChange={setItem} errors={ruleErrors(serverErrors, `${prefix}.item`)} currentFormula={initial?.item?.formula} />
      <RuleBlock title="Quanto" site="quantity" kinds={kindsFor(kinds, 'quantity')} value={quantity} onChange={setQuantity} errors={ruleErrors(serverErrors, `${prefix}.quantity`)} currentFormula={initial?.quantity?.formula} />
      <RuleBlock title="Quando entra" site="condition" kinds={kindsFor(kinds, 'condition')} value={when} onChange={setWhen} errors={ruleErrors(serverErrors, `${prefix}.when`)} currentFormula={initial?.when?.formula} />
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="Grupo (opcional)" hint="Agrupa as regras na lista, por exemplo Trilhos.">{(a) => <><input {...a} list="cfg-groups" className={input} maxLength={40} value={group} onChange={(e) => setGroup(e.target.value)} /><datalist id="cfg-groups">{groups.map((g) => <option key={g} value={g} />)}</datalist></>}</Field>
        {nonFixed ? <Field label="Unidade" error={serverErrors[`${prefix}.unitId`]?.join(' ')} hint="Obrigatória: o item muda conforme a regra. Informe o id da unidade do Estoque.">{(a) => <input {...a} className={input} value={unit} onChange={(e) => setUnit(e.target.value)} />}</Field> : null}
        <Field label="Perda % (opcional)" error={serverErrors[`${prefix}.scrapPct`]?.join(' ')} hint="De 0 a 100, ou escolha uma constante técnica.">{(a) => <NumberInput {...a} scale={4} value={scrapConstant ? null : scrap} disabled={!!scrapConstant} onChange={setScrap} />}</Field>
        <Field label="Perda pela constante técnica (opcional)">
          {(a) => (
            <select {...a} className={input} value={scrapConstant} onChange={(e) => setScrapConstant(e.target.value)}>
              <option value="">Usar o número ao lado</option>
              {constants.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}
            </select>
          )}
        </Field>
        <Field label="Observação (opcional)" className="sm:col-span-2">{(a) => <input {...a} className={input} maxLength={200} value={notes} onChange={(e) => setNotes(e.target.value)} />}</Field>
      </div>
    </EditDialog>
  )
}

interface Props {
  product: ProductRuleDoc | null
  lines: LineDoc[]
  onProduct: (p: ProductRuleDoc | null) => void
  onLines: (lines: LineDoc[]) => void
  kinds: RuleKindsDescription | undefined
  insights: RuleInsights
  serverErrors: Record<string, string[]>
  readOnly: boolean
  /** Abre o diálogo de uma regra a pedido de fora (roteiro de montagem, "Adicionar a primeira regra"). */
  focusLine?: string | null
}

/** Aba Regras de material (CFG-02a CA 32 a 35): o Produto no topo e as regras por grupo, em frases, com duplicar e reordenar. */
export function MaterialRulesTab({ product, lines, onProduct, onLines, kinds, insights, serverErrors, readOnly }: Props) {
  const [editing, setEditing] = useState<{ index: number | null } | null>(null)
  const ctx = useRuleContext()
  const groups = [...new Set(lines.map((l) => l.groupName).filter((g): g is string => !!g))]
  const insight = new Map(insights.lines.map((l) => [l.id, l]))
  const move = (i: number, d: number) => { const n = [...lines]; const [x] = n.splice(i, 1); n.splice(i + d, 0, x); onLines(n) }
  const duplicate = (i: number) => { const { id: _id, ...copy } = lines[i]; onLines([...lines.slice(0, i + 1), { ...copy, id: null }, ...lines.slice(i + 1)]) }
  const sentence = (l: LineDoc) => [l.item?.phrase, l.quantity?.phrase, l.when?.phrase ?? 'sempre'].filter(Boolean).join(' · ')
  const dialog = editing ? (
    <LineDialog initial={editing.index === null ? null : lines[editing.index]} kinds={kinds} groups={groups} serverErrors={{}} prefix="lines[0]" onCancel={() => setEditing(null)}
      onSave={(l) => { onLines(editing.index === null ? [...lines, l] : lines.map((x, i) => (i === editing.index ? l : x))); setEditing(null) }} />
  ) : null
  return (
    <div className="space-y-3">
      <ProductBlock key={product?.id ?? 'none'} product={product} onChange={onProduct} kinds={kinds} readOnly={readOnly} serverErrors={serverErrors} />
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-semibold">Regras de material<Dica nome="Quando entra" texto={CONFIGURATOR_DICAS.quandoEntra} /></h2>
        {readOnly || lines.length === 0 ? null : <button type="button" className={btnPrimary} disabled={lines.length >= LIMITS.lines} onClick={() => setEditing({ index: null })}>Nova regra de material</button>}
      </div>
      {lines.length === 0 ? (
        <EmptyState title="Nenhuma regra de material." description={product ? 'Cada regra diz qual item entra, quanto e quando.' : 'Comece pelo Produto deste configurador.'}
          action={readOnly || !product ? undefined : <button type="button" className={btnPrimary} onClick={() => setEditing({ index: null })}>Adicionar a primeira regra de material</button>} />
      ) : (
        <ul className="space-y-2">
          {lines.map((l, i) => {
            const info = l.id ? insight.get(l.id) : undefined
            const newGroup = i === 0 || lines[i - 1].groupName !== l.groupName
            return (
              <li key={l.id ?? i}>
                {newGroup ? <p className="mb-1 mt-2 text-sm font-semibold">{l.groupName ?? 'Sem grupo'}</p> : null}
                <div className="space-y-1 rounded-md border border-border bg-card p-3">
                  <div className="flex items-start justify-between gap-2">
                    <div className="min-w-0 space-y-1">
                      <p className="text-sm">{sentence(l) || 'Regra de material'}</p>
                      <RuleChips rule={{ ruleKind: [l.item, l.quantity, l.when].some((p) => p?.ruleKind === 'Free') ? 'Free' : null, issues: [...(l.item?.issues ?? []), ...(l.quantity?.issues ?? []), ...(l.when?.issues ?? []), ...(l.problems ?? [])] }}
                        extra={info && info.itemRepeats > 1 ? <StatusChip tone={info.scrapMismatch ? 'warn' : 'info'}>Este item aparece em {info.itemRepeats} regras{info.scrapMismatch ? ' com perdas diferentes' : ''}</StatusChip> : null} />
                    </div>
                    {readOnly ? null : <RowActions index={i} count={lines.length} label={`regra ${i + 1}`} onEdit={() => setEditing({ index: i })} onUp={() => move(i, -1)} onDown={() => move(i, 1)} onDuplicate={() => duplicate(i)} onDelete={() => onLines(lines.filter((_, j) => j !== i))} />}
                  </div>
                  <IssueList issues={[...(l.item?.issues ?? []), ...(l.quantity?.issues ?? []), ...(l.when?.issues ?? []), ...(l.problems ?? [])]} />
                </div>
              </li>
            )
          })}
        </ul>
      )}
      {dialog}
      {ctx.readOnly ? <p className="text-xs text-muted-foreground">Somente leitura.</p> : null}
    </div>
  )
}
