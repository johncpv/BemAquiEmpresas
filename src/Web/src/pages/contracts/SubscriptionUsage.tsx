import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { confirmSubscriptionUsage, getGetSubscriptionUsageQueryKey, reportSubscriptionUsage, setSubscriptionBillingByErp, useGetSubscriptionUsage } from '@/api/generated/bemaqui'
import type { SubscriptionUsageOverview, SubscriptionUsageView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { USAGE_DICAS, billingByErpLabel, competenceLabel, initialUsageDraft, usageDraftState, usageSourceLabel, usageStatus, variationText, type UsageDraft } from './subscription-usage'

/**
 * Itens da assinatura e quantidade por mês (REC-01g). Todo cartão mostra os itens (quantidade × preço). Na assinatura por uso (a do aplicativo), mostra também
 * o uso das competências, "Informar quantidade" (subscriptions.edit) e "Confirmar quantidade" na variação acima do limite (subscriptions.approve).
 */
export function SubscriptionUsage({ contractId, subscriptionId, onChanged }: { contractId: string; subscriptionId: string; onChanged: () => Promise<void> }) {
  const query = useGetSubscriptionUsage(contractId, subscriptionId)
  const queryClient = useQueryClient()
  const [done, setDone] = useState<string>()
  if (query.isPending) return <Skeleton className="h-20" />
  if (query.isError) return <ErrorState title="Não foi possível carregar os itens da assinatura." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  const o = query.data
  const refresh = async (message: string) => {
    setDone(message)
    await queryClient.invalidateQueries({ queryKey: getGetSubscriptionUsageQueryKey(contractId, subscriptionId) })
    await onChanged()
  }

  return (
    <section className="space-y-3 border-t border-border pt-3" aria-label="Itens da assinatura">
      <ItemsTable o={o} />
      {o.byUsage ? (
        <>
          <h4 className="flex items-center text-sm font-semibold">Quantidade por mês<Dica nome="Competência" texto={USAGE_DICAS.competencia} /></h4>
          <p className="text-xs text-muted-foreground">
            O aplicativo informa a quantidade de cada mês. {USAGE_DICAS.ultima} Variação acima de {o.variationLimitPct}% espera confirmação.
          </p>
          {done ? <p role="status" className="rounded-md border border-ok-soft bg-ok-soft p-2 text-sm font-semibold">{done}</p> : null}
          <BillingByErp o={o} contractId={contractId} subscriptionId={subscriptionId} onDone={refresh} />
          <Periods o={o} contractId={contractId} subscriptionId={subscriptionId} onDone={refresh} />
          <ReportForm o={o} contractId={contractId} subscriptionId={subscriptionId} onDone={refresh} />
        </>
      ) : null}
    </section>
  )
}

/**
 * Revisão A1: a cobrança automática da assinatura do aplicativo é opt-in. Mostra se o ERP gera os títulos e, para quem tem subscriptions.edit, liga ou
 * desliga com confirmação (ao ligar, nada retroativo: o primeiro título é o da competência com vencimento a 3 dias ou mais).
 */
function BillingByErp({ o, contractId, subscriptionId, onDone }: { o: SubscriptionUsageOverview; contractId: string; subscriptionId: string; onDone: (m: string) => Promise<void> }) {
  const canEdit = useCan('subscriptions.edit')
  const on = o.billingByErp ?? false
  return (
    <div className="flex flex-wrap items-center gap-2 rounded-md border border-border p-3 text-sm">
      <span className="flex items-center font-semibold">Cobrança pelo ERP<Dica nome="Cobrança pelo ERP" texto={USAGE_DICAS.cobrancaErp} /></span>
      <StatusChip tone={on ? 'ok' : 'info'}>{billingByErpLabel(on)}</StatusChip>
      {on && o.billingFrom ? <span className="text-xs text-muted-foreground tabular-nums">A partir de {competenceLabel(o.billingFrom)}</span> : null}
      {canEdit ? (
        <ConfirmDialog verb={on ? 'Desligar cobrança' : 'Ligar cobrança'} done={on ? 'Cobrança desligada' : 'Cobrança ligada'}
          title={on ? 'Desligar a cobrança pelo ERP?' : 'Ligar a cobrança pelo ERP?'}
          description={on
            ? 'O ERP deixa de gerar os títulos desta assinatura. Os títulos já gerados continuam valendo.'
            : 'O ERP passa a gerar o título de cada mês com a quantidade informada, sem cobrar meses passados. Confira se o aplicativo não emite o mesmo título, para o cliente não pagar em dobro.'}
          trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">{on ? 'Desligar cobrança' : 'Ligar cobrança'}</button>}
          onConfirm={async () => {
            const r = await setSubscriptionBillingByErp(contractId, subscriptionId, { enabled: !on, version: o.subscriptionVersion ?? 0 })
            await onDone(r.message)
          }} />
      ) : null}
    </div>
  )
}

function ItemsTable({ o }: { o: SubscriptionUsageOverview }) {
  if (o.items.length === 0) return <p className="text-sm text-muted-foreground">Sem itens: a mensalidade é o valor do plano.</p>
  return (
    <table className="w-full text-sm">
      <caption className="sr-only">Itens da assinatura</caption>
      <thead>
        <tr className="text-left text-xs text-muted-foreground"><th className="py-1 font-medium">Item</th><th className="py-1 text-right font-medium">Quantidade</th><th className="py-1 text-right font-medium">Preço unitário</th><th className="py-1 text-right font-medium">Total</th></tr>
      </thead>
      <tbody>
        {o.items.map((i) => (
          <tr key={i.id} className="border-t border-border">
            <td className="py-1">{i.description}</td>
            <td className="py-1 text-right tabular-nums">{i.quantity.toLocaleString('pt-BR')}</td>
            <td className="py-1 text-right"><Money value={i.unitPrice} /></td>
            <td className="py-1 text-right"><Money value={i.amount} className="font-semibold" /></td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

function Periods({ o, contractId, subscriptionId, onDone }: { o: SubscriptionUsageOverview; contractId: string; subscriptionId: string; onDone: (m: string) => Promise<void> }) {
  const shown = o.periods.filter((p) => p.id)
  if (shown.length === 0) return <p className="text-sm text-muted-foreground">Nenhuma quantidade informada ainda. Até o primeiro envio, vale a quantidade contratada.</p>
  return (
    <ul className="space-y-2" aria-label="Quantidade por competência">
      {[...shown].sort((a, b) => b.competence.localeCompare(a.competence)).map((p) => <PeriodRow key={p.competence} p={p} contractId={contractId} subscriptionId={subscriptionId} onDone={onDone} />)}
    </ul>
  )
}

function PeriodRow({ p, contractId, subscriptionId, onDone }: { p: SubscriptionUsageView; contractId: string; subscriptionId: string; onDone: (m: string) => Promise<void> }) {
  const canApprove = useCan('subscriptions.approve')
  const key = useIdempotencyKey()
  const status = usageStatus(p)
  const source = usageSourceLabel(p)
  const variation = variationText(p.variationPct)
  const pending = p.status === 'PendingConfirmation' && !p.billed
  return (
    <li className={`space-y-1 rounded-md border border-border p-3 ${pending ? 'border-l-4 border-l-warn' : ''}`}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold tabular-nums">{competenceLabel(p.competence)}</span>
        <StatusChip tone={status.tone}>{status.label}</StatusChip>
        <Money value={p.amount} className="font-semibold" />
        {variation ? <span className="flex items-center text-xs text-muted-foreground tabular-nums">{variation} sobre o último mês cobrado ou confirmado<Dica nome="Variação" texto={USAGE_DICAS.variacao} /></span> : null}
        {source && p.reportedAt ? <span className="text-xs text-muted-foreground">Informado {source} em {formatDate(p.reportedAt)}</span> : null}
      </div>
      <p className="text-xs text-muted-foreground tabular-nums">{p.lines.map((l) => `${l.quantity.toLocaleString('pt-BR')} × ${l.description}`).join(' · ')}</p>
      {pending && canApprove ? (
        <ConfirmDialog verb="Confirmar quantidade" done="Quantidade confirmada" title={`Confirmar a quantidade de ${competenceLabel(p.competence)}?`}
          description="O título do mês sai com estes valores na próxima geração de cobranças. Se a quantidade estiver errada, peça ao aplicativo um novo envio antes de confirmar."
          trigger={<button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Confirmar quantidade</button>}
          onConfirm={async () => {
            const r = await confirmSubscriptionUsage(contractId, subscriptionId, p.competence.slice(0, 7), { version: p.version }, key.options)
            key.renew()
            await onDone(r.message)
          }} />
      ) : null}
      {pending && !canApprove ? <p className="text-xs text-muted-foreground">Aguardando quem aprova assinaturas confirmar a quantidade.</p> : null}
    </li>
  )
}

function ReportForm({ o, contractId, subscriptionId, onDone }: { o: SubscriptionUsageOverview; contractId: string; subscriptionId: string; onDone: (m: string) => Promise<void> }) {
  const canEdit = useCan('subscriptions.edit')
  const key = useIdempotencyKey()
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState<UsageDraft>(() => initialUsageDraft(o))
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  if (!canEdit || o.items.length === 0) return null
  if (!open) {
    return (
      <button type="button" onClick={() => { setDraft(initialUsageDraft(o)); setError(undefined); setOpen(true) }} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">
        Informar quantidade
      </button>
    )
  }

  const state = usageDraftState(o, draft)
  const save = async () => {
    if (!state.input) return
    setBusy(true)
    try {
      const r = await reportSubscriptionUsage(contractId, subscriptionId, draft.month, state.input, key.options)
      key.renew()
      setOpen(false)
      await onDone(r.message)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível informar a quantidade.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="space-y-2 rounded-md border border-border p-3" onSubmit={(e) => { e.preventDefault(); void save() }} aria-label="Informar quantidade">
      <label className="block space-y-1 text-xs font-medium">
        <span className="inline-flex items-center">Competência<Dica nome="Competência" texto={USAGE_DICAS.competencia} /></span>
        <input type="month" value={draft.month} onChange={(e) => setDraft({ ...draft, month: e.target.value })} className={`${inputClass} tabular-nums`} />
        {state.errors.month ? <span className="block text-crit-ink">{state.errors.month}</span> : null}
      </label>
      {o.items.map((i) => (
        <label key={i.id} className="block space-y-1 text-xs font-medium">
          <span>{i.description} (<Money value={i.unitPrice} /> cada)</span>
          <input inputMode="numeric" value={draft.quantities[i.id] ?? ''} onChange={(e) => setDraft({ ...draft, quantities: { ...draft.quantities, [i.id]: e.target.value.replace(/[^0-9]/g, '') } })}
            className={`${inputClass} tabular-nums`} aria-invalid={!!state.errors[i.id]} />
          {state.errors[i.id] ? <span className="block text-crit-ink">{state.errors[i.id]}</span> : null}
        </label>
      ))}
      <p className="text-sm">Valor do mês: <Money value={state.amount} className="font-semibold" /></p>
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      <div className="flex gap-2">
        <button type="submit" disabled={busy || !state.input} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">Informar quantidade</button>
        <button type="button" onClick={() => setOpen(false)} className="rounded-md px-3 py-2 text-sm font-semibold">Cancelar</button>
      </div>
    </form>
  )
}
