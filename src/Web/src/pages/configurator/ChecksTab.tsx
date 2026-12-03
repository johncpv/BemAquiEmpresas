import { useState } from 'react'
import type { CheckDoc, RuleKindsDescription } from '@/api/generated/model'
import { EmptyState } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { LIMITS, carry } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, btnPrimary, input } from './fields'
import { RuleBlock } from './RuleBlock'
import { type RuleValue, emptyRule, ruleErrors } from './rule-value'
import { EditDialog, IssueList, RowActions, RuleChips } from './RulesCommon'
import { type Params, cleanParams, kindsFor } from './rules'

/** Formulário de uma verificação (CFG-02a CA 36): a condição que precisa ser verdadeira, a gravidade e a mensagem (aceita {chave}). */
export function CheckDialog({ initial, kinds, serverErrors, onSave, onCancel }: {
  initial: CheckDoc | null
  kinds: RuleKindsDescription | undefined
  serverErrors: Record<string, string[]>
  onSave: (check: CheckDoc) => void
  onCancel: () => void
}) {
  const options = kindsFor(kinds, 'check')
  const [rule, setRule] = useState<RuleValue>(() => (initial?.ruleKind ? { ruleKind: initial.ruleKind, ruleKindVersion: initial.ruleKindVersion ?? null, ruleParams: (initial.ruleParams ?? {}) as Params } : emptyRule(options[0])))
  const [severity, setSeverity] = useState<'Block' | 'Warn'>((initial?.severity as 'Block' | 'Warn' | undefined) ?? 'Block')
  const [message, setMessage] = useState(initial?.message ?? '')
  const [error, setError] = useState('')
  const submit = () => {
    const kind = options.find((k) => k.kind === rule.ruleKind)
    if (!kind) return setError('Escolha o tipo de verificação.')
    if (message.trim() === '') return setError('Escreva a mensagem que a pessoa vai ler.')
    const next: CheckDoc = { ...(initial ?? {}), id: initial?.id ?? null, severity, message: message.trim(), ruleKind: rule.ruleKind, ruleKindVersion: rule.ruleKindVersion ?? null, ruleParams: cleanParams(kind.fields, rule.ruleParams) }
    onSave(initial ? carry(initial, next) : next)
  }
  return (
    <EditDialog title={initial ? 'Verificação' : 'Nova verificação'} description="A verificação mostra a mensagem quando a condição não é verdadeira." onSave={submit} onCancel={onCancel} error={error}>
      <RuleBlock title="Condição que precisa ser verdadeira" site="check" kinds={options} value={rule} onChange={setRule} errors={ruleErrors(serverErrors, 'checks[0]')} currentFormula={initial?.formula} />
      <Field label="Quando falhar">
        {(a) => (
          <select {...a} className={input} value={severity} onChange={(e) => setSeverity(e.target.value as 'Block' | 'Warn')}>
            <option value="Block">Não pode seguir (bloqueia)</option>
            <option value="Warn">Só avisa</option>
          </select>
        )}
      </Field>
      <Field label="Mensagem" hint="Pode citar um valor com {chave}, por exemplo: A largura {largura_mm} passa do limite." error={serverErrors['checks[0].message']?.join(' ')}>
        {(a) => <input {...a} className={input} maxLength={200} value={message} onChange={(e) => { setMessage(e.target.value); setError('') }} />}
      </Field>
    </EditDialog>
  )
}

interface Props {
  checks: CheckDoc[]
  onChange: (checks: CheckDoc[]) => void
  kinds: RuleKindsDescription | undefined
  serverErrors: Record<string, string[]>
  readOnly: boolean
}

/** Aba Verificações (CFG-02a CA 36): bloqueios e avisos em frases, com gravidade e mensagem. */
export function ChecksTab({ checks, onChange, kinds, serverErrors, readOnly }: Props) {
  const [editing, setEditing] = useState<{ index: number | null } | null>(null)
  const move = (i: number, d: number) => { const n = [...checks]; const [x] = n.splice(i, 1); n.splice(i + d, 0, x); onChange(n) }
  const dialog = editing ? (
    <CheckDialog initial={editing.index === null ? null : checks[editing.index]} kinds={kinds} serverErrors={{}} onCancel={() => setEditing(null)}
      onSave={(c) => { onChange(editing.index === null ? [...checks, c] : checks.map((x, i) => (i === editing.index ? c : x))); setEditing(null) }} />
  ) : null
  if (checks.length === 0) {
    return (
      <>
        <EmptyState title="Nenhuma verificação." description="Verificações impedem ou avisam quando uma combinação de respostas não faz sentido, por exemplo uma largura acima do limite."
          action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={() => setEditing({ index: null })}>Nova verificação</button>} />
        {dialog}
      </>
    )
  }
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-semibold">Verificações<Dica nome="Verificação" texto={CONFIGURATOR_DICAS.verificacao} /></h2>
        {readOnly ? null : <button type="button" className={btnPrimary} disabled={checks.length >= LIMITS.checks} onClick={() => setEditing({ index: null })}>Nova verificação</button>}
      </div>
      <ul className="space-y-2">
        {checks.map((c, i) => {
          const errs = Object.entries(serverErrors).filter(([p]) => p.startsWith(`checks[${i}]`)).flatMap(([, m]) => m)
          return (
            <li key={c.id ?? i} className="space-y-1 rounded-md border border-border bg-card p-3">
              <div className="flex items-start justify-between gap-2">
                <div className="min-w-0 space-y-1">
                  <p className="text-sm">{c.phrase ?? 'Verificação'}</p>
                  <p className="text-sm text-muted-foreground">{c.message}</p>
                  <span className="inline-flex flex-wrap items-center gap-1">
                    <StatusChip tone={c.severity === 'Warn' ? 'warn' : 'crit'}>{c.severity === 'Warn' ? 'Só avisa' : 'Não pode seguir'}</StatusChip>
                    <RuleChips rule={c} />
                  </span>
                </div>
                {readOnly ? null : <RowActions index={i} count={checks.length} label={`verificação ${i + 1}`} onEdit={() => setEditing({ index: i })} onUp={() => move(i, -1)} onDown={() => move(i, 1)} onDelete={() => onChange(checks.filter((_, j) => j !== i))} />}
              </div>
              <IssueList issues={c.issues} />
              {errs.length > 0 ? <p role="alert" className="text-xs text-crit-ink">{errs.join(' ')}</p> : null}
            </li>
          )
        })}
      </ul>
      {dialog}
    </div>
  )
}
