import { useQuery } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { applyQuoteConfiguration, calculateQuoteConfiguration, getQuoteConfiguratorForm, listQuoteConfigurators } from '@/api/generated/bemaqui'
import type { QuoteConfigQuestion, QuoteConfigResult, QuoteItemView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { Money } from '@/components/ui/money'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Tag } from '@/components/ui/tag'
import { Dica } from '@/help/Dica'
import { answerValue, configurationProblems, QUOTE_CONFIG_DICAS } from './configuration'

interface Props {
  quoteId: string
  version: number
  /** Item que está sendo reconfigurado (nulo = item novo). */
  item?: QuoteItemView
  open: boolean
  onOpenChange: (open: boolean) => void
  onApplied: () => Promise<void>
}

/**
 * "Configurar" no item (CFG-03b CA 4 a 21), em 3 passos: 1. perguntas do Comercial (as da Engenharia ficam recolhidas), 2. resultado (nada é gravado) e
 * 3. "Aplicar ao item" com o antes e depois. Só o passo 3 muda o orçamento, e sempre com a confirmação. A lista de materiais só chega a quem vê custo.
 */
export function ConfigurePanel({ quoteId, version, item, open, onOpenChange, onApplied }: Props) {
  const [step, setStep] = useState<1 | 2 | 3>(1)
  const [chosen, setChosen] = useState<string | null>(null)
  const [answers, setAnswers] = useState<Record<string, string>>({})
  const [result, setResult] = useState<QuoteConfigResult | undefined>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | undefined>()
  const liveRef = useRef<HTMLParagraphElement>(null)
  const idempotency = useIdempotencyKey()

  const list = useQuery({ queryKey: ['quote-configurators'], queryFn: () => listQuoteConfigurators(), enabled: open })
  const configuratorId = chosen ?? (list.data?.length === 1 ? list.data[0].id : null)
  const form = useQuery({ queryKey: ['quote-configurator-form', configuratorId], queryFn: () => getQuoteConfiguratorForm(configuratorId!), enabled: open && !!configuratorId })

  const questions = form.data?.questions ?? []
  const valueOf = (q: QuoteConfigQuestion) => answers[q.key] ?? q.defaultValue ?? ''
  const commercial = questions.filter((q) => !q.answeredByEngineering)
  const engineering = questions.filter((q) => q.answeredByEngineering)
  const missing = commercial.filter((q) => q.required && valueOf(q).trim() === '')

  const payload = () => {
    const body: Record<string, unknown> = {}
    for (const q of questions) {
      const raw = answers[q.key]
      if (raw !== undefined && raw !== '') body[q.key] = answerValue(q.kind, raw)
      else if (!q.answeredByEngineering && q.defaultValue) body[q.key] = answerValue(q.kind, q.defaultValue)
    }
    return body
  }

  const reset = () => { setStep(1); setResult(undefined); setError(undefined); setAnswers({}); setChosen(null) }
  const close = (next: boolean) => { if (!next) reset(); onOpenChange(next) }

  const calculate = async () => {
    if (!configuratorId) return
    setBusy(true); setError(undefined)
    try {
      setResult(await calculateQuoteConfiguration(quoteId, { configuratorId, itemId: item?.id ?? null, answers: payload() as never }))
      setStep(2)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não deu para calcular agora. Tente de novo.')
    } finally { setBusy(false) }
  }

  const apply = async () => {
    if (!configuratorId || !result) return
    setBusy(true); setError(undefined)
    try {
      await applyQuoteConfiguration(quoteId, { configuratorId, itemId: item?.id ?? null, answers: payload() as never, version, productItemId: null, confirmProductOverride: false, discardAdjustments: false }, idempotency.options)
      idempotency.renew()
      await onApplied()
      close(false)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível aplicar ao item. Tente de novo.')
    } finally { setBusy(false) }
  }

  const stepTitle = ['1. Perguntas', '2. Resultado', '3. Aplicar ao item'][step - 1]
  const footer = (
    <>
      {step > 1 ? <button type="button" onClick={() => { setStep((s) => (s - 1) as 1 | 2); setError(undefined) }} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</button> : null}
      {step === 1 ? <button type="button" disabled={busy || !configuratorId || missing.length > 0} onClick={() => void calculate()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">{busy ? 'Calculando…' : 'Calcular'}</button> : null}
      {step === 2 ? <button type="button" disabled={!result || result.blocked} onClick={() => setStep(3)} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">Revisar o que vai mudar</button> : null}
      {step === 3 ? <button type="button" disabled={busy} onClick={() => void apply()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">{busy ? 'Aplicando…' : 'Aplicar ao item'}</button> : null}
    </>
  )

  return (
    <SidePanel open={open} onOpenChange={close} title="Configurar o item" description={stepTitle} footer={footer}>
      <p ref={liveRef} aria-live="polite" className="sr-only">{`Passo ${step} de 3: ${stepTitle}`}</p>
      {error ? <p role="alert" className="mb-3 rounded border border-crit-soft bg-crit-soft px-2 py-1 text-sm text-crit-ink">{error}</p> : null}
      {step === 1 ? (
        list.isPending || (configuratorId && form.isPending) ? <Skeleton className="h-40" />
          : list.isError ? <ErrorState title="Não deu para carregar os configuradores." onRetry={() => void list.refetch()} />
            : (list.data ?? []).length === 0 ? <EmptyState title="Nenhum configurador pronto para orçar." description="Peça à Engenharia para liberar a revisão de um configurador." />
              : (
                <div className="space-y-3">
                  {(list.data ?? []).length > 1 ? (
                    <label className="block space-y-1 text-xs font-medium">Configurador
                      <select value={configuratorId ?? ''} onChange={(e) => { setChosen(e.target.value || null); setAnswers({}) }} className={inputClass}>
                        <option value="">Escolha…</option>
                        {(list.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                      </select>
                    </label>
                  ) : null}
                  {form.isError ? <ErrorState title="Não deu para carregar as perguntas." onRetry={() => void form.refetch()} /> : null}
                  {commercial.map((q) => <QuestionField key={q.key} q={q} value={valueOf(q)} onChange={(v) => setAnswers((a) => ({ ...a, [q.key]: v }))} />)}
                  {engineering.length > 0 ? (
                    <details className="rounded-md border border-border p-2">
                      <summary className="cursor-pointer text-sm font-semibold">Dados que a Engenharia confirma<Dica nome="Estimado" texto={QUOTE_CONFIG_DICAS.estimado} /></summary>
                      <div className="mt-2 space-y-3">
                        {engineering.map((q) => <QuestionField key={q.key} q={q} value={valueOf(q)} onChange={(v) => setAnswers((a) => ({ ...a, [q.key]: v }))} />)}
                      </div>
                    </details>
                  ) : null}
                </div>
              )
      ) : null}
      {step === 2 && result ? <ResultView result={result} /> : null}
      {step === 3 && result ? (
        <div className="space-y-3 text-sm">
          <p className="font-semibold">O que vai mudar no item</p>
          <dl className="grid grid-cols-[8rem_minmax(0,1fr)] gap-x-3 gap-y-1">
            <dt className="text-muted-foreground">Antes</dt><dd>{item ? `${item.description} · ` : 'Item novo'}{item ? <Money value={item.unitPrice} /> : null}</dd>
            <dt className="text-muted-foreground">Depois</dt><dd>{result.description}{result.suggestedUnitPrice != null ? <> · <Money value={result.suggestedUnitPrice} /></> : null}</dd>
            <dt className="text-muted-foreground">Produto</dt><dd>{result.productName ?? 'A definir pela Engenharia'}</dd>
          </dl>
          {item?.priceOverridden ? <p className="text-xs text-muted-foreground">O preço que você digitou fica. O sugerido aparece ao lado, com "Usar sugerido".</p> : null}
          <p className="text-xs text-muted-foreground">Só a composição de Material é trocada; mão de obra, frete e as outras ficam como estão. O memorial é gravado agora e recebe um número.</p>
        </div>
      ) : null}
    </SidePanel>
  )
}

function QuestionField({ q, value, onChange }: { q: QuoteConfigQuestion; value: string; onChange: (v: string) => void }) {
  const id = `cfg-${q.key}`
  const label = `${q.label}${q.unit ? ` (${q.unit})` : ''}${q.required ? '' : ' (opcional)'}`
  let control
  if (q.options.length > 0) {
    control = <select id={id} value={value} onChange={(e) => onChange(e.target.value)} className={inputClass}><option value="">Escolha…</option>{q.options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}</select>
  } else if (q.kind === 'Boolean') {
    control = <select id={id} value={value} onChange={(e) => onChange(e.target.value)} className={inputClass}><option value="">Escolha…</option><option value="true">Sim</option><option value="false">Não</option></select>
  } else {
    control = <input id={id} value={value} inputMode={q.kind === 'Text' ? 'text' : 'decimal'} onChange={(e) => onChange(e.target.value)} className={inputClass + ' tabular-nums'} />
  }
  const range = q.min != null || q.max != null ? `Entre ${q.min ?? '—'} e ${q.max ?? '—'}.` : undefined
  return (
    <div className="space-y-1">
      <label htmlFor={id} className="block text-xs font-medium">{label}</label>
      {control}
      {q.helpText || range ? <p className="text-xs text-muted-foreground">{[q.helpText, range].filter(Boolean).join(' ')}</p> : null}
    </div>
  )
}

function ResultView({ result }: { result: QuoteConfigResult }) {
  const problems = configurationProblems(result)
  return (
    <div className="space-y-3 text-sm">
      {result.blocked ? <p role="alert" className="rounded border border-crit-soft bg-crit-soft px-2 py-1 font-semibold text-crit-ink">Não pode seguir</p> : null}
      {result.dependsOnEngineering
        ? <p><Tag>Depende da Engenharia</Tag><Dica nome="Depende da Engenharia" texto={QUOTE_CONFIG_DICAS.depende} /></p>
        : <p><Tag>Sugestão a validar</Tag><Dica nome="Sugestão a validar" texto={QUOTE_CONFIG_DICAS.sugestao} /></p>}
      <p className="text-xs text-muted-foreground">Cálculo sugerido pelo sistema: não substitui o projeto, a conferência da Engenharia nem a ART.</p>
      {problems.map((p) => <p key={p.message} className={p.blocking ? 'text-crit-ink' : 'text-warn-ink'}>{p.message}</p>)}
      <p className="font-semibold">{result.productName ?? 'A definir pela Engenharia'}</p>
      {result.specification.length > 0 ? (
        <ul className="space-y-0.5" aria-label="Especificação">
          {result.specification.map((s) => <li key={s.label}>{s.label}: <span className="tabular-nums">{s.value}{s.unit ? ` ${s.unit}` : ''}</span>{s.estimated ? <> <Tag>Estimado</Tag></> : null}</li>)}
        </ul>
      ) : null}
      <p>Preço sugerido {result.suggestedUnitPrice != null ? <Money value={result.suggestedUnitPrice} className="font-semibold" /> : <span className="text-muted-foreground">{result.priceMessage ?? 'sem preço sugerido'}</span>}</p>
      {result.materials ? (
        <details className="rounded-md border border-border p-2">
          <summary className="cursor-pointer font-semibold">Lista de materiais ({result.materialCount})</summary>
          <ul className="mt-2 space-y-1">
            {result.materials.map((m) => (
              <li key={m.itemId} className="flex justify-between gap-2"><span>{m.code} {m.name}: <span className="tabular-nums">{m.quantity}</span> {m.unitCode ?? ''}</span>{m.noCost ? <Tag>Sem custo</Tag> : <Money value={m.total ?? 0} />}</li>
            ))}
          </ul>
          {result.unitCost != null ? <p className="mt-2 text-xs text-muted-foreground">Custo unitário <Money value={result.unitCost} />{result.marginPct != null ? ` · margem ${result.marginPct}%` : ''}</p> : null}
        </details>
      ) : null}
    </div>
  )
}
