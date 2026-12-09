import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetChannelOrderFeesQueryKey, refreshChannelOrderFees, useGetChannelOrderFees } from '@/api/generated/bemaqui'
import type { ChannelOrderFeesDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate, formatMoney } from '@/lib/format'
import {
  FEE_DICAS, FEES_EMPTY, FEES_ERROR, FEES_TITLE, feeSourceLabel, feesLook, FINANCE_TITLE, FORECAST, NEXT_STEP_MARGIN, NEXT_STEP_MARGIN_SOON, NO_RECEIVABLE,
  PAYOUT_OVERDUE, PAYOUT_TO_CONFIRM, receivableStatusLabel, REFRESH_FEES, REFRESH_QUEUED,
} from './fees'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * Blocos "Tarifas do canal" e "Financeiro" da aba Canal do pedido (MKT-00l CA 21 e 22). Carregando, vazio e erro isolados: o erro daqui não derruba o Resumo.
 * A tabela vira cartões em tela estreita (até 400 px). "Atualizar tarifas" só enfileira; o título só aparece com `finance.view` (decidido no servidor).
 */
export function ChannelOrderFees({ channelOrderId }: { channelOrderId: string }) {
  const query = useGetChannelOrderFees(channelOrderId)
  if (query.isPending) return <div className="space-y-2" aria-busy="true" aria-label={FEES_TITLE}><Skeleton className="h-8" /><Skeleton className="h-20" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title={FEES_ERROR} message="O resto do pedido continua funcionando." onRetry={() => void query.refetch()} />
  }
  return <FeesView fees={query.data} />
}

export function FeesView({ fees }: { fees: ChannelOrderFeesDto }) {
  const look = feesLook(fees.feesState)
  const informed = fees.fees.length > 0
  return (
    <div className="space-y-4">
      <section aria-label={FEES_TITLE} className="space-y-2 rounded-md border border-border bg-card p-3">
        <header className="flex flex-wrap items-center gap-2">
          <h3 className="inline-flex items-center font-semibold">{FEES_TITLE}<Dica nome={FEES_TITLE} texto={FEE_DICAS.tarifas} /></h3>
          <StatusChip tone={look.tone}>{look.label}</StatusChip>
          {fees.feesState === 'Informed' ? <Dica nome={FORECAST} texto={FEE_DICAS.previsto} /> : null}
          {fees.payoutDateToConfirm ? <StatusChip tone="warn">{PAYOUT_TO_CONFIRM}</StatusChip> : null}
          {fees.canRefresh ? <RefreshFees orderId={fees.orderId} /> : null}
        </header>
        {informed ? <FeesTable fees={fees} /> : <p className="text-sm text-muted-foreground">{FEES_EMPTY}</p>}
        <dl className="grid grid-cols-2 gap-2 text-sm sm:grid-cols-4">
          <Amount label="Total do pedido" value={fees.gross} />
          <Amount label="Tarifas" value={fees.total} />
          <Amount label="Líquido esperado" value={fees.net} />
          <div>
            <dt className="text-xs text-muted-foreground">Repasse previsto</dt>
            <dd className="font-semibold tabular-nums">{fees.expectedPayoutDate ? formatDate(fees.expectedPayoutDate) : '—'}</dd>
          </div>
        </dl>
      </section>
      <FinanceBlock fees={fees} />
      <p className="text-sm">
        <span className="font-semibold text-muted-foreground" aria-disabled="true" title={NEXT_STEP_MARGIN_SOON}>{NEXT_STEP_MARGIN}</span>
        <span className="text-xs text-muted-foreground"> · {NEXT_STEP_MARGIN_SOON}</span>
      </p>
    </div>
  )
}

function FeesTable({ fees }: { fees: ChannelOrderFeesDto }) {
  return (
    <>
      {/* Até 400 px: cartões; acima, a tabela. */}
      <ul className="space-y-2 min-[401px]:hidden" aria-label="Tarifas">
        {fees.fees.map((f) => (
          <li key={`${f.kind}${f.stage}${f.source}`} className="rounded-md border border-border p-2 text-sm">
            <div className="flex justify-between gap-2"><span className="font-semibold">{f.label}</span><span className="tabular-nums">{signed(f.amount, f.direction)}</span></div>
            <div className="text-xs text-muted-foreground">{feeSourceLabel(f.source)}</div>
          </li>
        ))}
      </ul>
      <table className="hidden w-full text-sm min-[401px]:table">
        <thead>
          <tr className="text-left text-xs text-muted-foreground"><th className="py-1 font-normal">Tipo</th><th className="py-1 font-normal">Origem</th><th className="py-1 text-right font-normal">Valor</th></tr>
        </thead>
        <tbody>
          {fees.fees.map((f) => (
            <tr key={`${f.kind}${f.stage}${f.source}`} className="border-t border-border">
              <td className="py-1">{f.label}</td>
              <td className="py-1 text-muted-foreground">{feeSourceLabel(f.source)}</td>
              <td className="py-1 text-right tabular-nums">{signed(f.amount, f.direction)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  )
}

function FinanceBlock({ fees }: { fees: ChannelOrderFeesDto }) {
  if (!fees.canSeeReceivable) return null
  const r = fees.receivable
  return (
    <section aria-label={FINANCE_TITLE} className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <h3 className="font-semibold">{FINANCE_TITLE}</h3>
      {r ? (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <Link to="/app/financeiro/receber/$id" params={{ id: r.id }} className="font-semibold text-primary tabular-nums">{r.number}</Link>
            <StatusChip tone={r.status === 'Cancelled' ? 'neutral' : r.payoutOverdue ? 'crit' : r.status === 'Paid' ? 'ok' : 'info'}>{receivableStatusLabel(r.status)}</StatusChip>
            {r.payoutOverdue ? <StatusChip tone="crit">{PAYOUT_OVERDUE}</StatusChip> : null}
          </div>
          <dl className="grid grid-cols-2 gap-2 sm:grid-cols-4">
            <Amount label="Bruto" value={r.gross} />
            <Amount label="Tarifa esperada" value={r.expectedFee} />
            <Amount label="Líquido" value={r.net} />
            <Amount label="Saldo" value={r.balance} />
          </dl>
        </>
      ) : <p className="text-muted-foreground">{NO_RECEIVABLE}</p>}
      {fees.financePendings.length > 0 ? (
        <ul className="space-y-1" aria-label="Pendências do financeiro">
          {fees.financePendings.map((p) => <li key={`${p.kind}${p.detail ?? ''}`}>{p.reason}{p.detail ? `: ${p.detail}` : ''}</li>)}
        </ul>
      ) : null}
    </section>
  )
}

function RefreshFees({ orderId }: { orderId: string }) {
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const refresh = async () => {
    setBusy(true)
    setError(undefined)
    try {
      await refreshChannelOrderFees(orderId)
      notifySuccess(REFRESH_QUEUED)
      await client.invalidateQueries({ queryKey: getGetChannelOrderFeesQueryKey(orderId) })
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível pedir as tarifas. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <span className="ml-auto flex flex-col items-end gap-1">
      <button type="button" className={secondary} disabled={busy} onClick={() => void refresh()}>{REFRESH_FEES}</button>
      {error ? <span role="alert" className="text-xs text-crit-ink">{error}</span> : null}
    </span>
  )
}

function Amount({ label, value }: { label: string; value: number | null | undefined }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="font-semibold tabular-nums">{value == null ? '—' : formatMoney(value)}</dd>
    </div>
  )
}

function signed(amount: number, direction: string): string {
  return direction === 'Credit' ? `− ${formatMoney(amount)}` : formatMoney(amount)
}
