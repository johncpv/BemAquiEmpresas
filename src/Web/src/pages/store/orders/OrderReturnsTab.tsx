import { Link } from '@tanstack/react-router'
import { useGetSalesOrderReturns } from '@/api/generated/bemaqui'
import type { OrderReturnView } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { RETURN_DICAS, RETURNS_EMPTY, RETURNS_ERROR, returnStatusChip } from './returns'

const action = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground'

function ReturnCard({ r, orderId }: { r: OrderReturnView; orderId: string }) {
  const chip = returnStatusChip(r.status)
  return (
    <li className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-semibold tabular-nums">{r.number}</span>
        <StatusChip tone={chip.tone}>{chip.label}</StatusChip>
        <span className="font-semibold"><Money value={Number(r.total)} /></span>
      </div>
      <p className="text-muted-foreground tabular-nums">{r.completedAt ? `Concluída em ${formatDateTime(r.completedAt)}` : `Registrada em ${formatDateTime(r.requestedAt)}`}{r.stockLocationName ? ` · ${r.stockLocationName}` : ''}</p>
      {r.effectSummary ? <p>{r.effectSummary}</p> : null}
      <ul className="text-muted-foreground">{r.lines.map((l) => <li key={l.id}>{l.description}: <span className="tabular-nums">{Number(l.quantity).toLocaleString('pt-BR', { maximumFractionDigits: 4 })}</span>{l.lossLabel ? ` · não volta (${l.lossLabel})` : ''}</li>)}</ul>
      {r.status === 'Requested' ? <Link to={'/app/loja/pedidos/$id/devolucao' as never} params={{ id: orderId } as never} className={action}>Continuar</Link> : null}
    </li>
  )
}

/** MKT-00k2: aba Devoluções do pedido pago fora: as concluídas e a em registro; vazio com "Registrar devolução"; erro com "Tentar de novo" (CA 18). */
export function OrderReturnsTab({ orderId }: { orderId: string }) {
  const query = useGetSalesOrderReturns(orderId)
  const canApprove = useCan('sales.approve')
  if (query.isPending) return <Skeleton className="h-32" />
  if (query.isError || !query.data) return <ErrorState title={RETURNS_ERROR} message="Tente de novo em instantes." onRetry={() => void query.refetch()} />
  const view = query.data
  const register = view.available && canApprove && !view.open
    ? <Link to={'/app/loja/pedidos/$id/devolucao' as never} params={{ id: orderId } as never} className={action}>Registrar devolução</Link>
    : null
  const items = [...(view.open ? [view.open] : []), ...view.returns]
  return (
    <div className="space-y-3">
      <p className="text-sm text-muted-foreground">Reembolso pelo canal<Dica nome="Reembolso pelo canal" texto={RETURN_DICAS.reembolso} />: {view.refundNotice}</p>
      {items.length === 0
        ? <EmptyState title={RETURNS_EMPTY} description={view.available ? 'Quando a mercadoria chegar, registre a devolução e dê entrada no estoque.' : view.unavailableReason ?? undefined} action={register} />
        : (
          <>
            {register}
            <ul className="space-y-2" aria-label="Devoluções do pedido">{items.map((r) => <ReturnCard key={r.id} r={r} orderId={orderId} />)}</ul>
          </>
        )}
    </div>
  )
}
