import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetChannelOrderIncidentsQueryKey, useGetChannelOrderBySalesOrder, useGetChannelOrderIncidents } from '@/api/generated/bemaqui'
import type { ChannelIncidentActionResult } from '@/api/generated/model'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { Deadline, Detail, IncidentActions, KindChip, NextStep } from './ChannelIncidentsPage'
import { deadlineStripe, INCIDENTS_ERROR, INCIDENTS_ERROR_HINT, ORDER_INCIDENTS_EMPTY, SYSTEM_DID } from './incidents'

/**
 * Aba "Ocorrências" do pedido de venda vindo do canal (MKT-00k1 CA 22, telas §9): o que o sistema fez sozinho ("Cancelado pelo comprador no canal. Reserva
 * liberada.") e as ocorrências e tarefas do pedido, abertas e resolvidas, com as mesmas saídas da lista. Só montada em pedido de origem "Marketplace" e para
 * quem tem `marketplaces.view`.
 */
export function ChannelOrderIncidents({ salesOrderId }: { salesOrderId: string }) {
  const order = useGetChannelOrderBySalesOrder(salesOrderId)
  const query = useGetChannelOrderIncidents(order.data?.id ?? '', undefined, { query: { enabled: !!order.data } })
  const client = useQueryClient()
  const [next, setNext] = useState<ChannelIncidentActionResult | null>(null)
  const refresh = async (result?: ChannelIncidentActionResult) => {
    if (result) setNext(result)
    if (order.data) await client.invalidateQueries({ queryKey: getGetChannelOrderIncidentsQueryKey(order.data.id) })
  }
  if (order.isPending || (order.data && query.isPending)) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-20" /></div>
  if (order.isError || !order.data || query.isError || !query.data) {
    return <ErrorState title={INCIDENTS_ERROR} message={INCIDENTS_ERROR_HINT} onRetry={() => { void order.refetch(); void query.refetch() }} />
  }
  const view = query.data
  return (
    <section className="space-y-3">
      {view.systemActions.length > 0 ? (
        <div className="rounded-md border border-border bg-card p-3 text-sm">
          <p className="mb-1 text-xs font-semibold text-muted-foreground">{SYSTEM_DID}</p>
          <ul className="space-y-1">{view.systemActions.map((a) => <li key={a}>{a}</li>)}</ul>
        </div>
      ) : null}
      {next ? <NextStep step={next.nextStep} salesOrderId={next.row.salesOrderId} onBack={() => setNext(null)} /> : null}
      {view.items.length === 0 ? <EmptyState title={ORDER_INCIDENTS_EMPTY} /> : (
        <ul className="space-y-2" aria-label="Ocorrências do pedido">
          {view.items.map((r) => (
            <li key={r.id} className={cn('space-y-2 rounded-md border border-border bg-card p-3', deadlineStripe(r.deadlineState))}>
              <Deadline row={r} />
              <div className="flex flex-wrap items-baseline justify-between gap-2">
                <KindChip row={r} />
                {r.amount != null ? <span className="font-semibold tabular-nums">{formatMoney(r.amount)}</span> : null}
              </div>
              <Detail row={r} />
              <IncidentActions row={r} onDone={refresh} />
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
