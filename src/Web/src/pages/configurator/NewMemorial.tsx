import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { calculateConfiguration, getConfigurationForm, getListConfigurationsQueryKey, listConfigurationForms, saveConfiguration } from '@/api/generated/bemaqui'
import type { ConfigurationView, ConfiguratorFormQuestions, QuestionDoc } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { notifySuccess } from '@/components/ui/messages'
import { StatusChip } from '@/components/ui/status-chip'
import { btn, btnPrimary } from './fields'
import { type AnswerDraft, buildAnswers, formatQuantity } from './simulation'
import { QuestionField } from './SimulatePanel'
import { memorialAnswers, memorialChips } from './memorial'

/** Campos das perguntas do memorial: as da Engenharia mostram o valor inicial que o cálculo vai usar ("Estimado") enquanto ninguém informa. */
export function AnswerFields({ questions, answers, errors, onChange }: { questions: readonly QuestionDoc[]; answers: AnswerDraft; errors: Record<string, string | undefined>; onChange: (key: string, value: string) => void }) {
  return (
    <div className="space-y-2">
      {questions.map((q) => (
        <QuestionField key={q.key} question={q} value={answers[q.key] ?? ''} error={errors[q.key]}
          suggestion={q.answeredBy === 'Engineering' && q.defaultValue ? { value: q.defaultValue, unit: q.unitLabel } : undefined} onChange={(v) => onChange(q.key, v)} />
      ))}
      {questions.some((q) => q.answeredBy === 'Engineering' && q.defaultValue) ? (
        <p className="text-xs text-muted-foreground">Medida da Engenharia em branco usa o valor sugerido e fica marcada <b>Estimado</b> no memorial.</p>
      ) : null}
    </div>
  )
}

/**
 * "Novo memorial" (CFG-03a, Experiência): escolhe um configurador liberado, responde, calcula sem gravar nada e só então oferece "Salvar memorial"
 * (número na gravação, uma chave por clique para não gravar dois).
 */
export function NewMemorial({ onSaved }: { onSaved: (id: string) => void }) {
  const client = useQueryClient()
  const { options, renew } = useIdempotencyKey()
  const [open, setOpen] = useState(false)
  const [form, setForm] = useState<ConfiguratorFormQuestions | null>(null)
  const [answers, setAnswers] = useState<AnswerDraft>({})
  const [touched, setTouched] = useState(false)
  const [result, setResult] = useState<ConfigurationView | null>(null)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<{ message: string; fields: Record<string, string> } | null>(null)
  const questions = useMemo(() => form?.questions ?? [], [form])
  const built = useMemo(() => buildAnswers(questions, answers), [questions, answers])
  const fieldErrors = { ...(touched ? built.errors : {}), ...(problem?.fields ?? {}) }

  const reset = () => { setForm(null); setAnswers({}); setTouched(false); setResult(null); setProblem(null) }
  const search = async (term: string): Promise<ComboOption[]> => (await listConfigurationForms({ q: term || undefined })).map((f) => ({ id: f.id, label: `${f.code} · ${f.name}` }))
  const choose = async (option: ComboOption | null) => {
    reset()
    if (!option) return
    try {
      const loaded = await getConfigurationForm(option.id)
      setForm(loaded)
      setAnswers(memorialAnswers(loaded.questions))
    } catch (error) {
      setProblem({ message: error instanceof Error ? error.message : 'Não foi possível abrir o configurador.', fields: {} })
    }
  }
  const fail = (error: unknown) => {
    if (error instanceof ApiError) {
      const fields = Object.fromEntries(Object.entries(error.fields).map(([path, messages]) => [path.replace(/^inputs\./, ''), messages.join(' ')]))
      setProblem({ message: error.message, fields })
    } else setProblem({ message: 'Não foi possível calcular. Tente de novo.', fields: {} })
  }
  const calculate = async () => {
    setTouched(true)
    if (!form || Object.keys(built.errors).length > 0) return
    setBusy(true); setProblem(null)
    try { setResult(await calculateConfiguration({ configuratorId: form.id, answers: built.body })) } catch (error) { setResult(null); fail(error) } finally { setBusy(false) }
  }
  const save = async () => {
    if (!form) return
    setBusy(true); setProblem(null)
    try {
      const saved = await saveConfiguration({ configuratorId: form.id, answers: built.body }, options)
      renew()
      await client.invalidateQueries({ queryKey: getListConfigurationsQueryKey() })
      notifySuccess(`Memorial ${saved.number} salvo`)
      setOpen(false)
      onSaved(saved.id!)
    } catch (error) { fail(error) } finally { setBusy(false) }
  }

  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (o) reset() }}>
      <Dialog.Trigger asChild><button type="button" className={btnPrimary}>Novo memorial</button></Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-32px)] w-[min(640px,calc(100vw-32px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-md border border-border bg-popover text-popover-foreground shadow-lg max-sm:inset-0 max-sm:max-h-none max-sm:w-full max-sm:translate-x-0 max-sm:translate-y-0 max-sm:rounded-none">
          <div className="flex-1 space-y-4 overflow-y-auto p-5">
            <Dialog.Title className="text-base font-semibold">Novo memorial</Dialog.Title>
            <Dialog.Description className="text-sm text-muted-foreground">Calcular não grava nada. O memorial recebe número quando você salvar.</Dialog.Description>
            <div className="space-y-1 text-sm">
              <span className="font-medium">Configurador</span>
              <Combobox aria-label="Configurador" queryKey={['configuration-forms']} search={search} placeholder="Buscar pelo código ou nome"
                selected={form ? { id: form.id, label: `${form.code} · ${form.name}` } : null} value={form?.id} onChange={(o) => void choose(o)} />
              {form ? <p className="text-xs text-muted-foreground">Revisão liberada {form.revision}.</p> : null}
            </div>
            {form ? (
              questions.length === 0 ? <p className="text-sm text-muted-foreground">Este configurador não tem perguntas.</p>
                : <AnswerFields questions={questions} answers={answers} errors={fieldErrors} onChange={(k, v) => { setAnswers((a) => ({ ...a, [k]: v })); setResult(null) }} />
            ) : null}
            {problem && Object.keys(problem.fields).length === 0 ? <p role="alert" className="rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">{problem.message}</p> : null}
            <div role="status" aria-live="polite" className="text-sm">
              {busy ? 'Calculando…' : result ? <ResultSummary view={result} /> : null}
            </div>
          </div>
          <div className="flex justify-end gap-2 border-t border-border p-3">
            <Dialog.Close className={btn}>Fechar</Dialog.Close>
            <button type="button" className={btn} disabled={!form || busy} onClick={() => void calculate()}>Calcular</button>
            <button type="button" className={btnPrimary} disabled={!result || busy} onClick={() => void save()}>Salvar memorial</button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function ResultSummary({ view }: { view: ConfigurationView }) {
  const lines = view.lines.filter((l) => !l.isRemoved)
  return (
    <div className="space-y-2 rounded-md border border-border p-3">
      <p><b>Produto:</b> {view.product.item ? `${view.product.item.code} · ${view.product.item.name}` : 'Produto não definido (a Engenharia define na validação)'}</p>
      <p className="tabular-nums"><b>{lines.length}</b> {lines.length === 1 ? 'item' : 'itens'} na lista de materiais</p>
      <span className="flex flex-wrap gap-1">{memorialChips(view).map((c) => <StatusChip key={c.label} tone={c.tone}>{c.label}</StatusChip>)}</span>
      <ul className="space-y-0.5 text-xs">
        {lines.slice(0, 8).map((l) => <li key={l.sequence} className="tabular-nums">{l.item ? `${l.item.code} · ${l.item.name}` : 'Item pendente'} — {formatQuantity(l.quantity)} {l.item?.unitCode ?? ''}</li>)}
        {lines.length > 8 ? <li className="text-muted-foreground">e mais {lines.length - 8}…</li> : null}
      </ul>
    </div>
  )
}
