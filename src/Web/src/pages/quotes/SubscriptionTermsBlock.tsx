import { type ReactNode, useState } from 'react'
import { saveQuoteSubscription, useGetQuoteSubscription } from '@/api/generated/bemaqui'
import type { AdjustmentIndex, FirstMonthMode, QuoteSubscriptionView, SubscriptionStartMode } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { inputClass } from '@/components/form/form-utils'
import { DateInput, MoneyInput, PercentInput } from '@/components/form/inputs'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { today } from '../finance/receivables/receivables'
import { ADJUSTMENTS, FIRST_MONTH, START_EVENTS, START_MODES, SUBSCRIPTION_DICAS, type TermsDraft, termsBody, termsErrors, toDraft } from './subscriptions'

interface Props { quoteId: string; itemId: string; version: number; editable: boolean; refresh: () => Promise<void> }

/**
 * "Condições da assinatura" da linha do plano (REC-01a CA 2 e 3): já vem com os padrões (vencimento dia 10, início na aprovação, 12 meses, sem carência,
 * 1º mês cheio, IPCA, multa de 30% e 30 dias de aviso). Uma coluna no celular. Sem subscriptions.view, só o aviso.
 */
export function SubscriptionTermsBlock({ quoteId, itemId, version, editable, refresh }: Props) {
  const canView = useCan('subscriptions.view')
  const canEdit = useCan('subscriptions.edit')
  const query = useGetQuoteSubscription(quoteId, itemId, { query: { enabled: canView } })
  if (!canView) return <p className="text-xs text-muted-foreground">As condições da assinatura são restritas a quem vê Assinaturas.</p>
  if (query.isPending) return <Skeleton className="h-40" />
  if (query.isError) return <ErrorState title="Não foi possível carregar as condições da assinatura." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  return <TermsForm key={`${itemId}-${version}`} view={query.data} quoteId={quoteId} itemId={itemId} version={version} editable={editable && canEdit} refresh={refresh} />
}

function TermsForm({ view, quoteId, itemId, version, editable, refresh }: { view: QuoteSubscriptionView } & Omit<Props, 'editable'> & { editable: boolean }) {
  const [d, setD] = useState<TermsDraft>(() => toDraft(view))
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [message, setMessage] = useState<string | undefined>()
  const [saved, setSaved] = useState(false)
  const set = <K extends keyof TermsDraft>(k: K, v: TermsDraft[K]) => { setD((x) => ({ ...x, [k]: v })); setSaved(false) }
  const execution = view.stages.filter((s) => s.role === 'Execution')

  const save = async () => {
    setMessage(undefined)
    const local = termsErrors(d, view.hasProject, today())
    setErrors(local)
    if (Object.keys(local).length > 0) return
    try {
      await saveQuoteSubscription(quoteId, itemId, termsBody(d, version))
      setSaved(true)
      await refresh()
    } catch (e) {
      if (e instanceof ApiError) {
        setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0] ?? ''])))
        setMessage(e.message)
      } else setMessage('Não foi possível salvar as condições.')
    }
  }

  const field = (name: string, label: ReactNode, input: ReactNode) => (
    <label className="space-y-1 text-xs font-medium">
      <span className="inline-flex items-center">{label}</span>
      {input}
      {errors[name] ? <span role="alert" className="block text-xs text-crit-ink">{errors[name]}</span> : null}
    </label>
  )

  return (
    <section aria-label="Condições da assinatura" className="space-y-3 rounded-md border border-border bg-muted p-3">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h4 className="text-sm font-semibold">Condições da assinatura</h4>
        <span className="text-xs text-muted-foreground">{view.summary}</span>
      </div>
      <fieldset disabled={!editable} className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        {field('monthlyAmount', 'Mensalidade', <MoneyInput value={d.monthlyAmount} onChange={(v) => set('monthlyAmount', v)} />)}
        {field('dueDay', <>Dia de vencimento<Dica nome="Dia de vencimento" texto={SUBSCRIPTION_DICAS.vencimento} /></>,
          <input type="number" min={1} max={28} value={d.dueDay} onChange={(e) => set('dueDay', e.target.value)} className={inputClass} />)}
        {field('startMode', 'Início da cobrança',
          <select value={d.startMode} onChange={(e) => set('startMode', e.target.value as SubscriptionStartMode)} className={inputClass}>
            {START_MODES.map((m) => <option key={m.value} value={m.value} disabled={m.value === 'Event' && !view.hasProject}>{m.label}</option>)}
          </select>)}
        {d.startMode === 'Date' ? field('startDate', 'Data de início', <DateInput value={d.startDate} onChange={(v) => set('startDate', v)} />) : null}
        {d.startMode === 'Event' ? field('triggerEvent', 'Evento',
          <select value={d.triggerEvent} onChange={(e) => set('triggerEvent', e.target.value)} className={inputClass}>
            <option value="">Escolha</option>
            {START_EVENTS.filter((ev) => ev.value !== 'StageCompleted' || execution.length > 0).map((ev) => <option key={ev.value} value={ev.value}>{ev.label}</option>)}
          </select>) : null}
        {d.startMode === 'Event' && d.triggerEvent === 'StageCompleted' ? field('triggerStageCode', 'Etapa',
          <select value={d.triggerStageCode} onChange={(e) => set('triggerStageCode', e.target.value)} className={inputClass}>
            <option value="">Escolha</option>
            {execution.map((s) => <option key={s.code} value={s.code}>{s.code} — {s.name}</option>)}
          </select>) : null}
        {field('fidelityMonths', 'Fidelidade (meses)', <input type="number" min={0} max={60} value={d.fidelityMonths} onChange={(e) => set('fidelityMonths', e.target.value)} className={inputClass} />)}
        {field('freeMonths', <>Meses de carência<Dica nome="Carência" texto={SUBSCRIPTION_DICAS.carencia} /></>,
          <input type="number" min={0} value={d.freeMonths} onChange={(e) => set('freeMonths', e.target.value)} className={inputClass} />)}
        {field('firstMonthMode', <>1º mês<Dica nome="1º mês proporcional" texto={SUBSCRIPTION_DICAS.proporcional} /></>,
          <select value={d.firstMonthMode} onChange={(e) => set('firstMonthMode', e.target.value as FirstMonthMode)} className={inputClass}>
            {FIRST_MONTH.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
          </select>)}
        {field('adjustmentIndex', 'Reajuste anual',
          <select value={d.adjustmentIndex} onChange={(e) => set('adjustmentIndex', e.target.value as AdjustmentIndex)} className={inputClass}>
            {ADJUSTMENTS.map((a) => <option key={a.value} value={a.value}>{a.label}</option>)}
          </select>)}
        {d.adjustmentIndex === 'Fixed' ? field('adjustmentFixedPct', '% de reajuste', <PercentInput value={d.adjustmentFixedPct} onChange={(v) => set('adjustmentFixedPct', v)} />) : null}
        {field('earlyCancelFeePct', <>Multa de rescisão (%)<Dica nome="Multa de rescisão" texto={SUBSCRIPTION_DICAS.multa} /></>,
          <PercentInput value={d.earlyCancelFeePct} onChange={(v) => set('earlyCancelFeePct', v)} />)}
        {field('noticeDays', 'Aviso prévio (dias)', <input type="number" min={0} max={365} value={d.noticeDays} onChange={(e) => set('noticeDays', e.target.value)} className={inputClass} />)}
      </fieldset>
      {message ? <p role="alert" className="text-xs text-crit-ink">{message}</p> : null}
      {editable ? (
        <div className="flex flex-wrap items-center gap-2">
          <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar condições</button>
          {saved ? <span role="status" className="text-xs text-ok-ink">Condições salvas</span> : null}
        </div>
      ) : null}
    </section>
  )
}
