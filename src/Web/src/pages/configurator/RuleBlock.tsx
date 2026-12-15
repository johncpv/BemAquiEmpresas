import { useState } from 'react'
import type { RuleKindDescription } from '@/api/generated/model'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, input } from './fields'
import { RuleForm } from './RuleForm'
import { useRuleContext } from './rule-context'
import type { RuleValue } from './rule-value'
import { type Site, cleanParams, defaultParams, phraseOf } from './rules'

/** Um bloco de regra: escolher o tipo (nome, explicação, exemplo) e preencher o formulário dele, com a frase aparecendo enquanto se preenche. */
export function RuleBlock({ title, site, kinds, value, onChange, errors, hideKinds = [], currentFormula, variableId }: {
  title: string
  site: Site
  kinds: readonly RuleKindDescription[]
  value: RuleValue
  onChange: (value: RuleValue) => void
  errors: Record<string, string>
  hideKinds?: string[]
  /** Fórmula gerada hoje: "Trocar para fórmula livre" abre o campo já com ela (CA 24). */
  currentFormula?: string | null
  /** O cálculo em edição (quando o bloco é de um cálculo já gravado): a análise da fórmula livre usa. */
  variableId?: string
}) {
  const ctx = useRuleContext()
  // Ao trocar para fórmula livre guarda a regra pronta de origem e o texto gerado: voltar só é oferecido enquanto o texto não foi alterado (CFG-02d CA 4).
  const [origin, setOrigin] = useState<{ rule: RuleValue; formula: string } | null>(null)
  const available = kinds.filter((k) => !hideKinds.includes(k.kind))
  const kind = kinds.find((k) => k.kind === value.ruleKind)
  const phraseCtx = { scope: ctx.scope, tables: ctx.tables, itemName: (id: string) => ctx.itemLabel(id) ?? 'item' }
  const free = value.ruleKind === 'Free'
  const canReturn = free && origin !== null && String(value.ruleParams.formula ?? '') === origin.formula
  const choose = (name: string) => {
    const next = kinds.find((k) => k.kind === name)
    if (next) onChange({ ruleKind: next.kind, ruleKindVersion: null, ruleParams: defaultParams(next.fields) })
  }
  return (
    <fieldset className="space-y-2 rounded-md border border-border p-3">
      <legend className="px-1 text-sm font-semibold">{title}{free ? <Dica nome="Fórmula livre" texto={CONFIGURATOR_DICAS.formulaLivre} /> : <Dica nome="Regra pronta" texto={CONFIGURATOR_DICAS.regraPronta} />}</legend>
      <Field label="Tipo de regra" error={errors['']} hint={kind ? `${kind.explanation} Exemplo: ${kind.example}.` : undefined}>
        {(a) => (
          <select {...a} className={input} disabled={ctx.readOnly} value={value.ruleKind} onChange={(e) => choose(e.target.value)}>
            {value.ruleKind === '' ? <option value="">Escolher o tipo</option> : null}
            {available.map((k) => <option key={k.kind} value={k.kind}>{k.name}</option>)}
          </select>
        )}
      </Field>
      {kind ? <RuleForm fields={kind.fields} value={value.ruleParams} site={site} errors={errors} variableId={variableId}
        tableKind={value.ruleKind === 'PickByRange' ? 'Range' : value.ruleKind === 'PickByCombination' ? 'Exact' : undefined}
        onChange={(ruleParams) => onChange({ ...value, ruleParams })} /> : null}
      {kind && value.ruleKind !== 'Always' ? <p className="text-sm" aria-live="polite"><span className="text-muted-foreground">Frase: </span><b className="font-medium">{phraseOf(value.ruleKind, cleanParams(kind.fields, value.ruleParams), phraseCtx)}</b></p> : null}
      {!ctx.readOnly && kinds.some((k) => k.kind === 'Free') && !free && value.ruleKind !== '' && value.ruleKind !== 'Always' && value.ruleKind !== 'FixedItem' ? (
        <p className="text-xs">
          <button type="button" className="font-medium text-primary underline-offset-2 hover:underline"
            onClick={() => { setOrigin({ rule: value, formula: currentFormula ?? '' }); onChange({ ruleKind: 'Free', ruleKindVersion: null, ruleParams: { formula: currentFormula ?? '' } }) }}>Trocar para fórmula livre</button>
        </p>
      ) : null}
      {!ctx.readOnly && free ? (
        <>
          <p role="note" className="text-xs text-muted-foreground">Em fórmula livre esta regra deixa de ter o formulário: quem mexer depois edita o texto.</p>
          {canReturn ? (
            <p className="text-xs"><button type="button" className="font-medium text-primary underline-offset-2 hover:underline" onClick={() => { onChange(origin!.rule); setOrigin(null) }}>Voltar para a regra pronta</button></p>
          ) : null}
        </>
      ) : null}
    </fieldset>
  )
}
