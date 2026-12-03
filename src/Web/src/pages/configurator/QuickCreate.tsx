import { useState } from 'react'
import type { ConstantDoc, QuestionDoc, RuleKindsDescription, VariableDoc } from '@/api/generated/model'
import { CalculationDialog } from './CalculationsTab'
import { newConstant, newQuestion, suggestKey, uniqueKey } from './configurator'
import { Field, NumberInput, input } from './fields'
import { EditDialog } from './RulesCommon'
import type { ScopeOption } from './rules'

export type QuickKind = ScopeOption['kind']
export type Created = { kind: 'question'; value: QuestionDoc } | { kind: 'constant'; value: ConstantDoc } | { kind: 'calculation'; value: VariableDoc }

/** "+ Criar…" no próprio campo (CFG-02a CA 21 e 22): formulário curto por cima da regra; quem chama grava o rascunho e devolve o valor com id. */
export function QuickCreateDialog({ kind, takenKeys, kinds, onDone }: { kind: QuickKind; takenKeys: readonly string[]; kinds: RuleKindsDescription | undefined; onDone: (created: Created | null) => void }) {
  const [label, setLabel] = useState('')
  const [unit, setUnit] = useState('')
  const [qKind, setQKind] = useState<'Decimal' | 'Integer' | 'Boolean'>('Decimal')
  const [value, setValue] = useState<number | null>(null)
  const [error, setError] = useState('')
  if (kind === 'calculation') {
    return <CalculationDialog initial={null} kinds={kinds} takenKeys={takenKeys} onCancel={() => onDone(null)} onSave={(v) => onDone({ kind: 'calculation', value: v })} />
  }
  const key = uniqueKey(suggestKey(label), takenKeys)
  const submit = () => {
    if (label.trim() === '' || key === '') return setError('Informe o rótulo.')
    if (kind === 'question') onDone({ kind: 'question', value: { ...newQuestion(null), key, label: label.trim(), kind: qKind, unitLabel: unit.trim() || null } })
    else onDone({ kind: 'constant', value: { ...newConstant(), key, label: label.trim(), unitLabel: unit.trim() || null, value } })
  }
  return (
    <EditDialog title={kind === 'question' ? 'Nova pergunta' : 'Nova constante técnica'} description="O rascunho é salvo ao criar, para a regra poder usar o valor." saveLabel="Criar e usar" onSave={submit} onCancel={() => onDone(null)} error={error}>
      <Field label="Rótulo">{(a) => <input {...a} className={input} maxLength={80} value={label} onChange={(e) => { setLabel(e.target.value); setError('') }} />}</Field>
      <Field label="Unidade (opcional)">{(a) => <input {...a} className={input} maxLength={12} value={unit} onChange={(e) => setUnit(e.target.value)} />}</Field>
      {kind === 'question' ? (
        <Field label="Tipo de resposta">
          {(a) => (
            <select {...a} className={input} value={qKind} onChange={(e) => setQKind(e.target.value as 'Decimal' | 'Integer' | 'Boolean')}>
              <option value="Decimal">Número decimal</option>
              <option value="Integer">Número inteiro</option>
              <option value="Boolean">Sim ou não</option>
            </select>
          )}
        </Field>
      ) : <Field label="Valor (opcional)" hint="Sem valor, a constante fica como valor não cadastrado.">{(a) => <NumberInput {...a} scale={6} value={value} onChange={setValue} />}</Field>}
      <p className="text-xs text-muted-foreground">Chave: {key || '(vem do rótulo)'}</p>
    </EditDialog>
  )
}
