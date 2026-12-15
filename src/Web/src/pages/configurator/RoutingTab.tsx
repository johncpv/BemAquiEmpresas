import { useState } from 'react'
import { useListRoutingTemplates } from '@/api/generated/bemaqui'
import type { RoutingReferenceDoc, RoutingRuleDoc, RuleKindsDescription, RulePartDoc } from '@/api/generated/model'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { Field, btnPrimary, input } from './fields'
import { RuleBlock } from './RuleBlock'
import { type RuleValue, emptyRule, ruleErrors } from './rule-value'
import { EditDialog, IssueList, RowActions, RuleChips } from './RulesCommon'
import { type Params, cleanParams, kindsFor } from './rules'
import { ROUTING_DICAS } from './routing-dicas'
import { MAX_ROUTING_RULES, routingStepsOf, rulesOutsideReference } from './routing'

const toValue = (part: RulePartDoc | null | undefined): RuleValue | null => (part?.ruleKind ? { ruleKind: part.ruleKind, ruleKindVersion: part.ruleKindVersion ?? null, ruleParams: (part.ruleParams ?? {}) as Params } : null)

function asPart(value: RuleValue, kinds: RuleKindsDescription | undefined, site: 'quantity' | 'condition'): RulePartDoc {
  const kind = kindsFor(kinds, site).find((k) => k.kind === value.ruleKind)
  return { ruleKind: value.ruleKind, ruleKindVersion: value.ruleKindVersion ?? null, ruleParams: kind ? cleanParams(kind.fields, value.ruleParams) : value.ruleParams }
}

const always = (kinds: RuleKindsDescription | undefined) => emptyRule(kindsFor(kinds, 'condition').find((k) => k.kind === 'Always') ?? kindsFor(kinds, 'condition')[0])
const fixedHours = (kinds: RuleKindsDescription | undefined) => emptyRule(kindsFor(kinds, 'quantity').find((k) => k.kind === 'Fixed') ?? kindsFor(kinds, 'quantity')[0])

/** Formulário da regra de roteiro (CFG-06 CA 1): a etapa (letra), "Quando entra" e, opcional, as horas calculadas. */
export function RoutingRuleDialog({ initial, code, stepLabel, kinds, serverErrors, prefix, onSave, onCancel }: {
  initial: RoutingRuleDoc | null
  code: string
  stepLabel: string | null
  kinds: RuleKindsDescription | undefined
  serverErrors: Record<string, string[]>
  prefix: string
  onSave: (rule: RoutingRuleDoc) => void
  onCancel: () => void
}) {
  const [when, setWhen] = useState<RuleValue>(() => toValue(initial?.when) ?? always(kinds))
  const [useHours, setUseHours] = useState(!!initial?.hours)
  const [hours, setHours] = useState<RuleValue>(() => toValue(initial?.hours) ?? fixedHours(kinds))
  const [notes, setNotes] = useState(initial?.notes ?? '')
  const [error, setError] = useState('')
  const submit = () => {
    const whenPart = when.ruleKind === 'Always' ? null : asPart(when, kinds, 'condition')
    const hoursPart = useHours ? asPart(hours, kinds, 'quantity') : null
    if (!whenPart && !hoursPart) return setError('Defina quando a etapa entra ou as horas. Com "Sempre" e as horas do roteiro, a regra não muda nada.')
    onSave({ ...(initial ?? {}), id: initial?.id ?? null, code, stepLabel, when: whenPart, hours: hoursPart, notes: notes.trim() || null })
  }
  return (
    <EditDialog title={`Etapa ${code}${stepLabel ? ` · ${stepLabel}` : ''}`} description="A regra ajusta esta etapa na OS gerada pelo memorial validado do item." onSave={submit} onCancel={onCancel} error={error}>
      <RuleBlock title="Quando entra" site="condition" kinds={kindsFor(kinds, 'condition')} value={when} onChange={setWhen} errors={ruleErrors(serverErrors, `${prefix}.when`)} currentFormula={initial?.when?.formula} />
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={useHours} onChange={(e) => { setUseHours(e.target.checked); setError('') }} />
        Calcular as horas desta etapa<Dica nome="Horas da etapa" texto={ROUTING_DICAS.horas} />
      </label>
      {useHours ? <RuleBlock title="Horas" site="quantity" kinds={kindsFor(kinds, 'quantity')} value={hours} onChange={setHours} errors={ruleErrors(serverErrors, `${prefix}.hours`)} currentFormula={initial?.hours?.formula} /> : null}
      <Field label="Observação (opcional)">{(a) => <input {...a} className={input} maxLength={200} value={notes} onChange={(e) => setNotes(e.target.value)} />}</Field>
    </EditDialog>
  )
}

interface Props {
  rules: RoutingRuleDoc[]
  reference: RoutingReferenceDoc | null
  onRules: (rules: RoutingRuleDoc[]) => void
  onReference: (reference: RoutingReferenceDoc | null) => void
  kinds: RuleKindsDescription | undefined
  serverErrors: Record<string, string[]>
  readOnly: boolean
  /** Depois de salvar uma regra, o próximo passo é simular. */
  onSimulate: () => void
}

/**
 * Aba Roteiro (CFG-06 CA 1 a 3): escolhe um roteiro de referência da Engenharia só para listar as etapas e, por letra, diz quando a etapa entra e quantas
 * horas leva. As regras se ligam à letra; a OS usa o roteiro que recebeu e ignora as letras que ele não tem.
 */
export function RoutingTab({ rules, reference, onRules, onReference, kinds, serverErrors, readOnly, onSimulate }: Props) {
  const [editing, setEditing] = useState<{ code: string; stepLabel: string | null; index: number | null } | null>(null)
  const [savedOne, setSavedOne] = useState(false)
  const routings = useListRoutingTemplates({ situation: 'active', pageSize: 100 })
  const options = routings.data?.items ?? []
  const chosen = options.find((r) => r.id === reference?.routingTemplateId) ?? null
  const steps = routingStepsOf(chosen, rules)
  const outside = rulesOutsideReference(rules, chosen)
  const dialog = editing ? (
    <RoutingRuleDialog initial={editing.index === null ? null : rules[editing.index]} code={editing.code} stepLabel={editing.stepLabel} kinds={kinds}
      serverErrors={editing.index === null ? {} : serverErrors} prefix={`routingRules[${editing.index ?? 0}]`} onCancel={() => setEditing(null)}
      onSave={(r) => { onRules(editing.index === null ? [...rules, r] : rules.map((x, i) => (i === editing.index ? r : x))); setEditing(null); setSavedOne(true) }} />
  ) : null

  const picker = (
    <Field label="Roteiro de referência" hint="Só lista as etapas nesta aba. A OS usa o roteiro que ela recebeu.">
      {(a) => (
        <select {...a} className={input} disabled={readOnly} value={reference?.routingTemplateId ?? ''}
          onChange={(e) => { const r = options.find((o) => o.id === e.target.value); onReference(r ? { routingTemplateId: r.id, label: r.name } : null) }}>
          <option value="">Escolher o roteiro</option>
          {options.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}
          {reference?.routingTemplateId && !chosen ? <option value={reference.routingTemplateId}>{reference.label ?? 'Roteiro escolhido'}</option> : null}
        </select>
      )}
    </Field>
  )

  if (routings.isLoading) return <Skeleton className="h-32" />
  if (routings.isError && rules.length === 0) {
    return <ErrorState title="Não foi possível carregar os roteiros." message="Confira se você pode ver os roteiros da Engenharia e tente de novo." onRetry={() => void routings.refetch()} />
  }
  if (!chosen && rules.length === 0) {
    return (
      <div className="space-y-3">
        <h2 className="text-base font-semibold">Roteiro<Dica nome="Roteiro de referência" texto={ROUTING_DICAS.roteiroReferencia} /></h2>
        <EmptyState title="Escolha um roteiro de referência para ajustar as etapas pelo memorial."
          description="Com o roteiro escolhido, cada etapa ganha uma regra de quando entra e de quantas horas leva. Sem regras, a OS segue o roteiro como ele é."
          action={readOnly ? undefined : <div className="mx-auto max-w-sm text-left">{picker}</div>} />
      </div>
    )
  }

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-end justify-between gap-2">
        <h2 className="text-base font-semibold">Roteiro<Dica nome="Roteiro de referência" texto={ROUTING_DICAS.roteiroReferencia} /></h2>
        <div className="w-full max-w-sm">{picker}</div>
      </div>
      {savedOne && !readOnly ? (
        <p role="status" className="flex flex-wrap items-center gap-2 rounded-md border border-border bg-muted px-3 py-2 text-sm">
          Regra pronta. Salve o rascunho e simule para ver as etapas e as horas de uma obra.
          <button type="button" className={btnPrimary} onClick={() => { setSavedOne(false); onSimulate() }}>Simular</button>
        </p>
      ) : null}
      {outside.length > 0 ? (
        <p role="note" className="rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
          O roteiro de referência não tem {outside.length === 1 ? 'a etapa' : 'as etapas'} {outside.join(', ')}. A regra fica guardada e só vale em roteiro que tenha a mesma letra.
        </p>
      ) : null}
      <ul className="space-y-2">
        {steps.map((s) => {
          const index = s.ruleIndex
          const rule = index === null ? null : rules[index]
          const errs = index === null ? [] : Object.entries(serverErrors).filter(([p]) => p.startsWith(`routingRules[${index}]`)).flatMap(([, m]) => m)
          const issues = rule ? [...(rule.when?.issues ?? []), ...(rule.hours?.issues ?? []), ...(rule.problems ?? [])] : []
          return (
            <li key={s.code} className="space-y-1 rounded-md border border-border bg-card p-3">
              <div className="flex items-start justify-between gap-2">
                <div className="min-w-0 space-y-1">
                  <p className="text-sm">
                    <b className="font-semibold tabular-nums">{s.code}</b>{s.name ? ` · ${s.name}` : ''}
                  </p>
                  <p className="text-sm text-muted-foreground">
                    {rule ? [rule.when?.phrase ? `Entra ${rule.when.phrase}` : 'Entra sempre', rule.hours?.phrase ? `horas: ${rule.hours.phrase}` : 'horas do roteiro'].join(' · ') : 'Sem regra: segue o roteiro.'}
                  </p>
                  {rule ? <span className="inline-flex flex-wrap items-center gap-1"><RuleChips rule={{ ruleKind: [rule.when, rule.hours].some((p) => p?.ruleKind === 'Free') ? 'Free' : null, issues }} /></span> : null}
                </div>
                {readOnly ? null : index === null ? (
                  <button type="button" className={btnPrimary} disabled={rules.length >= MAX_ROUTING_RULES} onClick={() => setEditing({ code: s.code, stepLabel: s.name, index: null })}>Criar regra</button>
                ) : (
                  <RowActions index={index} count={rules.length} label={`regra da etapa ${s.code}`} onEdit={() => setEditing({ code: s.code, stepLabel: rule?.stepLabel ?? s.name, index })}
                    onDelete={() => onRules(rules.filter((_, j) => j !== index))} />
                )}
              </div>
              <IssueList issues={issues} />
              {errs.length > 0 ? <p role="alert" className="text-xs text-crit-ink">{errs.join(' ')}</p> : null}
            </li>
          )
        })}
      </ul>
      {dialog}
    </div>
  )
}
