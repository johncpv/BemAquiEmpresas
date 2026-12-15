import { useState } from 'react'
import type { RuleInsights, RuleKindsDescription, UsageRef, VariableDoc } from '@/api/generated/model'
import { EmptyState } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { LIMITS, carry, suggestKey, uniqueKey } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, NumberInput, btn, btnPrimary, input } from './fields'
import { calculationOrder } from './dependencies'
import { RuleBlock } from './RuleBlock'
import { UsedInButton } from './UsedIn'
import { type RuleValue, emptyRule, issueText, ruleErrors } from './rule-value'
import { EditDialog, IssueList, RowActions, RuleChips, UsesChips } from './RulesCommon'
import { type Params, cleanParams, kindsFor } from './rules'

/** Formulário de um cálculo (CFG-02a CA 20): tipo de regra pronta, rótulo, unidade, casas decimais e "Aparece na especificação"; a chave fica em "Avançado". */
export function CalculationDialog({ initial, kinds, takenKeys, serverErrors, onSave, onCancel }: {
  initial: VariableDoc | null
  kinds: RuleKindsDescription | undefined
  takenKeys: readonly string[]
  serverErrors?: Record<string, string[]>
  onSave: (variable: VariableDoc) => void
  onCancel: () => void
}) {
  const options = kindsFor(kinds, 'calculation')
  const [label, setLabel] = useState(initial?.label ?? '')
  const [key, setKey] = useState(initial?.key ?? '')
  const [keyEdited, setKeyEdited] = useState(!!initial)
  const [unit, setUnit] = useState(initial?.unitLabel ?? '')
  const [decimals, setDecimals] = useState<number | null>(initial?.decimals ?? null)
  const [inSpec, setInSpec] = useState(initial?.inSpecification ?? false)
  const [checkQuality, setCheckQuality] = useState(initial?.checkOnQuality ?? false)
  const [rule, setRule] = useState<RuleValue>(() => (initial?.ruleKind ? { ruleKind: initial.ruleKind, ruleKindVersion: initial.ruleKindVersion ?? null, ruleParams: (initial.ruleParams ?? {}) as Params } : emptyRule(options[0])))
  const [error, setError] = useState('')
  const finalKey = keyEdited ? key : uniqueKey(suggestKey(label), takenKeys)
  const submit = () => {
    const kind = options.find((k) => k.kind === rule.ruleKind)
    if (label.trim() === '') return setError('Informe o rótulo do cálculo.')
    if (!kind) return setError('Escolha o tipo de regra.')
    if (finalKey === '') return setError('Use letras no rótulo ou digite a chave em "Avançado".')
    const next: VariableDoc = {
      ...(initial ?? {}), id: initial?.id ?? null, key: finalKey, label: label.trim(), unitLabel: unit.trim() || null, decimals, inSpecification: inSpec, checkOnQuality: checkQuality,
      ruleKind: rule.ruleKind, ruleKindVersion: rule.ruleKindVersion ?? null, ruleParams: cleanParams(kind.fields, rule.ruleParams),
    }
    onSave(initial ? carry(initial, next) : next)
  }
  return (
    <EditDialog title={initial ? `Cálculo: ${initial.label}` : 'Novo cálculo'} onSave={submit} onCancel={onCancel} error={error}>
      <div className="grid gap-3 sm:grid-cols-3">
        <Field label="Rótulo" className="sm:col-span-2" hint="Como aparece nas telas, por exemplo Área.">{(a) => <input {...a} className={input} maxLength={80} value={label} onChange={(e) => { setLabel(e.target.value); setError('') }} />}</Field>
        <Field label="Unidade (opcional)">{(a) => <input {...a} className={input} maxLength={12} value={unit} onChange={(e) => setUnit(e.target.value)} />}</Field>
        <Field label="Casas decimais (opcional)" hint="De 0 a 6.">{(a) => <NumberInput {...a} scale={0} value={decimals} onChange={(n) => setDecimals(n === null ? null : Math.min(6, Math.max(0, Math.trunc(n))))} />}</Field>
        <label className="flex items-center gap-2 text-sm sm:col-span-2"><input type="checkbox" checked={inSpec} onChange={(e) => setInSpec(e.target.checked)} />Aparece na especificação</label>
        <label className="flex items-center gap-2 text-sm sm:col-span-2"><input type="checkbox" checked={checkQuality} onChange={(e) => setCheckQuality(e.target.checked)} />Conferir na Qualidade<Dica nome="Conferir na Qualidade" texto={CONFIGURATOR_DICAS.conferirQualidade} /></label>
      </div>
      <RuleBlock title="Como calcular" site="calculation" kinds={options} value={rule} onChange={setRule} variableId={initial?.id ?? undefined} currentFormula={initial?.formula} errors={serverErrors ? ruleErrors(serverErrors, 'variables[0]') : {}} />
      <details className="text-sm">
        <summary className="cursor-pointer font-medium">Avançado</summary>
        <Field label="Chave" hint="O nome do cálculo dentro das fórmulas livres. Só muda no rascunho da primeira revisão.">
          {(a) => <input {...a} className={input} maxLength={40} value={finalKey} onChange={(e) => { setKey(e.target.value); setKeyEdited(true) }} />}
        </Field>
      </details>
    </EditDialog>
  )
}

interface Props {
  variables: VariableDoc[]
  onChange: (variables: VariableDoc[]) => void
  kinds: RuleKindsDescription | undefined
  insights: RuleInsights
  otherKeys: readonly string[]
  serverErrors: Record<string, string[]>
  readOnly: boolean
  onGo: (ref: UsageRef) => void
  onDelete: (variable: VariableDoc, usedBy: readonly UsageRef[]) => void
}

/** Aba Cálculos (CFG-02a CA 20 a 25): a lista com rótulo, tipo, frase e chips "usa:"; "Ver a fórmula" mostra o texto gerado, só leitura. */
export function CalculationsTab({ variables, onChange, kinds, insights, otherKeys, serverErrors, readOnly, onGo, onDelete }: Props) {
  const [editing, setEditing] = useState<{ index: number | null } | null>(null)
  const [shown, setShown] = useState<Set<string>>(new Set())
  // CFG-02d CA 8: a lista na ordem em que o motor calcula, com o nível de cada cálculo.
  const [ordered, setOrdered] = useState(false)
  const rows = ordered ? calculationOrder(variables, insights) : variables.map((variable) => ({ variable, level: null as number | null }))
  const usage = new Map(insights.usage.map((u) => [u.id, u]))
  const kindName = (k?: string | null) => kindsFor(kinds, 'calculation').find((x) => x.kind === k)?.name ?? k ?? ''
  const takenKeys = (except: number | null) => [...otherKeys, ...variables.filter((_, i) => i !== except).map((v) => v.key ?? "")]
  const dialog = editing ? (
    <CalculationDialog initial={editing.index === null ? null : variables[editing.index]} kinds={kinds} takenKeys={takenKeys(editing.index)} serverErrors={undefined}
      onCancel={() => setEditing(null)}
      onSave={(v) => { onChange(editing.index === null ? [...variables, v] : variables.map((x, i) => (i === editing.index ? v : x))); setEditing(null) }} />
  ) : null
  if (variables.length === 0) {
    return (
      <>
        <EmptyState title="Nenhum cálculo ainda." description="Cálculos são valores intermediários, como a área ou o peso, que as regras de material reaproveitam. Crie quando precisar."
          action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={() => setEditing({ index: null })}>Novo cálculo</button>} />
        {dialog}
      </>
    )
  }
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-semibold">Cálculos<Dica nome="Cálculo" texto={CONFIGURATOR_DICAS.calculo} /></h2>
        <span className="flex flex-wrap items-center gap-2">
          <button type="button" className={btn} aria-pressed={ordered} onClick={() => setOrdered((o) => !o)}>{ordered ? 'Ver na ordem da lista' : 'Ver na ordem de cálculo'}</button>
          <Dica nome="Ordem de cálculo" texto={CONFIGURATOR_DICAS.ordemDeCalculo} />
          {readOnly ? null : <button type="button" className={btnPrimary} disabled={variables.length >= LIMITS.variables} onClick={() => setEditing({ index: null })}>Novo cálculo</button>}
        </span>
      </div>
      <ul className="space-y-2">
        {rows.map(({ variable: v, level }) => {
          const i = variables.indexOf(v)
          const u = v.id ? usage.get(v.id) : undefined
          const errs = Object.entries(serverErrors).filter(([p]) => p.startsWith(`variables[${i}]`)).flatMap(([, m]) => m)
          const uid = v.id ?? String(i)
          return (
            <li key={uid} className="space-y-1 rounded-md border border-border bg-card p-3">
              <div className="flex items-start justify-between gap-2">
                <div className="min-w-0 space-y-1">
                  <p className="font-semibold">{level !== null ? <span className="mr-2 rounded-sm bg-muted px-1.5 py-0.5 text-xs font-medium tabular-nums">Nível {level}</span> : null}{v.label}{v.unitLabel ? <span className="font-normal text-muted-foreground"> ({v.unitLabel})</span> : null}</p>
                  <p className="text-sm text-muted-foreground">{kindName(v.ruleKind)}{v.phrase ? ` · ${v.phrase}` : ''}</p>
                  <RuleChips rule={v} />
                  <UsesChips uses={u?.uses ?? []} onGo={onGo} />
                  <UsedInButton id={v.id} label={v.label ?? v.key ?? ''} />
                </div>
                {readOnly ? null : <RowActions index={i} count={variables.length} label={`cálculo ${v.label}`} onEdit={() => setEditing({ index: i })} onDelete={() => onDelete(v, u?.usedBy ?? [])} />}
              </div>
              <IssueList issues={v.issues} />
              {errs.length > 0 ? <p role="alert" className="text-xs text-crit-ink">{errs.join(' ')}</p> : null}
              {v.formula ? (
                <p className="text-xs">
                  <button type="button" className="font-medium text-primary underline-offset-2 hover:underline" aria-expanded={shown.has(uid)}
                    onClick={() => setShown((s) => { const n = new Set(s); if (n.has(uid)) n.delete(uid); else n.add(uid); return n })}>{shown.has(uid) ? 'Esconder a fórmula' : 'Ver a fórmula'}</button>
                </p>
              ) : null}
              {v.formula && shown.has(uid) ? <pre className="overflow-x-auto rounded-md bg-muted p-2 font-mono text-xs">{v.formula}</pre> : null}
              <span className="sr-only">{issueText(v.issues)}</span>
            </li>
          )
        })}
      </ul>
      {dialog}
    </div>
  )
}
