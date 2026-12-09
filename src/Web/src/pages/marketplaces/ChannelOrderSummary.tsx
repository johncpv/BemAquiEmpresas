import { Link } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { useGetChannelOrderBySalesOrder } from '@/api/generated/bemaqui'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime, formatMoney } from '@/lib/format'
import { ChannelOrderFees } from './ChannelOrderFees'
import { ChannelOrderResult } from './ChannelOrderResult'
import { channelStatusLabel, importLook, PAID_IN_CHANNEL } from './orders'

/**
 * Aba "Canal" do pedido de venda (MKT-00j1, telas): o Resumo do que veio do canal, somente leitura. O comprador aparece mascarado (o apelido completo não sai da API).
 * Só é montada em pedido de origem "Marketplace" e para quem tem `marketplaces.view`.
 */
export function ChannelOrderSummary({ salesOrderId }: { salesOrderId: string }) {
  const query = useGetChannelOrderBySalesOrder(salesOrderId)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-24" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="Não foi possível carregar o pedido do canal" message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
  }
  const o = query.data
  const look = importLook(o.importState, o.reasons)
  return (
    <section className="space-y-3">
      <StatusChip tone={look.tone}><look.Icon aria-hidden="true" className="size-4" />{look.label}</StatusChip>
      <dl className="grid gap-2 rounded-md border border-border bg-card p-3 text-sm sm:grid-cols-3">
        <Item label="Conta">{o.channelName} — {o.accountName}</Item>
        <Item label="Pedido no canal"><span className="tabular-nums">{o.externalId}</span></Item>
        <Item label="Situação no canal">{channelStatusLabel(o.status)}{o.paidInChannel ? ` · ${PAID_IN_CHANNEL}` : ''}</Item>
        <Item label="Data"><span className="tabular-nums">{formatDateTime(o.orderedAt)}</span></Item>
        <Item label="Frete"><span className="tabular-nums">{formatMoney(o.shippingAmount)}</span></Item>
        <Item label="Total"><span className="tabular-nums">{formatMoney(o.total)}</span></Item>
        {o.buyer ? <Item label="Comprador">{o.buyer}</Item> : null}
      </dl>
      {o.pendings.filter((p) => !p.resolvedAt).length > 0 ? (
        <ul className="space-y-1 text-sm" aria-label="Pendências">
          {o.pendings.filter((p) => !p.resolvedAt).map((p) => <li key={`${p.kind}${p.detail ?? ''}`}>{p.reason}{p.detail ? `: ${p.detail}` : ''}</li>)}
        </ul>
      ) : null}
      {/* MKT-00l: tarifas do canal e o título contra o canal, com carregando, vazio e erro próprios. */}
      <ChannelOrderFees channelOrderId={o.id} />
      {/* MKT-00n: quanto sobrou neste pedido (receita − custo − tarifas − imposto). */}
      <ChannelOrderResult channelOrderId={o.id} />
      <Link to="/app/canais/pedidos" search={{ conta: o.accountId } as never} className="text-sm font-semibold text-primary">Ver os pedidos do canal</Link>
    </section>
  )
}

function Item({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="font-semibold">{children}</dd>
    </div>
  )
}
