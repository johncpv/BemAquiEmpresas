import { Link } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { getGetChannelOrderBySalesOrderQueryKey, getListChannelPendingsQueryKey, useGetChannelOrderBySalesOrder, useListChannelPendings } from '@/api/generated/bemaqui'
import { Dica } from '@/help/Dica'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime, formatMoney } from '@/lib/format'
import { ChannelOrderFees } from './ChannelOrderFees'
import { ChannelOrderInvoice } from './ChannelOrderInvoice'
import { ChannelOrderResult } from './ChannelOrderResult'
import { channelBadge, channelStatusLabel, importLook, openInChannel, orderNumber, PAID_IN_CHANNEL } from './orders'
import { PendingActions } from './ChannelPendingsPage'
import { BUYER_DIFFERS, CHANNEL_FULFILLMENT_EFFECT, GENERIC_LINE, PENDING_DICAS } from './pendings'
import { BuyerDataBlocks, ProtectedData } from './BuyerDataBlocks'

/**
 * Aba "Canal" do pedido de venda (MKT-00j1, telas): o Resumo do que veio do canal. O comprador aparece mascarado no resumo (apelido, cidade e UF); o
 * dado completo fica nos blocos Comprador e Entrega (MKT-00o), por permissão. MKT-00j2: "Carrinho com N pedidos", "Enviado pelo canal", linha com produto genérico e as pendências abertas com as saídas.
 * Só é montada em pedido de origem "Marketplace" e para quem tem `marketplaces.view`.
 */
export function ChannelOrderSummary({ salesOrderId }: { salesOrderId: string }) {
  const query = useGetChannelOrderBySalesOrder(salesOrderId)
  const pendings = useListChannelPendings({ channelOrderId: query.data?.id }, { query: { enabled: !!query.data } })
  const client = useQueryClient()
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
        <Item label="Pedido no canal"><span className="break-all tabular-nums">{channelBadge(o) ?? orderNumber(o)}</span></Item>
        <Item label="Situação no canal">{channelStatusLabel(o.status)}{o.paidInChannel ? ` · ${PAID_IN_CHANNEL}` : ''}</Item>
        <Item label="Data"><span className="tabular-nums">{formatDateTime(o.orderedAt)}</span></Item>
        {o.shipmentModeName ? <Item label="Envio">{o.shipmentModeName}</Item> : null}
        <Item label="Frete"><span className="tabular-nums">{formatMoney(o.shippingAmount)}</span></Item>
        <Item label="Total"><span className="tabular-nums">{formatMoney(o.total)}</span></Item>
        <Item label="Comprador">
          {[o.buyer, [o.buyerCity, o.buyerState].filter(Boolean).join('/')].filter(Boolean).join(' · ') || '—'}
          <span className="block text-xs font-normal"><ProtectedData /></span>
        </Item>
        {o.cartSize > 1 ? <Item label="Carrinho">Carrinho com <span className="tabular-nums">{o.cartSize}</span> pedidos</Item> : null}
      </dl>
      {/* MKT-01e CA 23: o pedido no painel do canal, em outra aba. */}
      {o.panelUrl ? <a href={o.panelUrl} target="_blank" rel="noopener noreferrer" className="inline-block text-sm font-semibold text-primary">{openInChannel(o.channelName)}</a> : null}
      {/* MKT-00o: Comprador e Entrega por permissão, cada um com a sua rota e a leitura registrada. */}
      <BuyerDataBlocks channelOrderId={o.id} purgedAt={o.buyerDataPurgedAt} />
      {o.fulfillment === 'Channel' ? <p className="text-sm"><StatusChip tone="info">{CHANNEL_FULFILLMENT_EFFECT}</StatusChip></p> : null}
      {o.buyerDiffersFromRegistry ? <p className="text-sm text-warn-ink">{BUYER_DIFFERS}</p> : null}
      {o.lines.some((l) => l.isGeneric || !l.productId) ? (
        <ul className="space-y-1 text-sm" aria-label="Linhas do canal">
          {o.lines.filter((l) => l.isGeneric || !l.productId).map((l) => (
            <li key={l.lineNumber}>{l.title ?? l.listingExternalId}: {l.isGeneric
              ? <span className="inline-flex items-center"><StatusChip tone="info">{GENERIC_LINE}</StatusChip><Dica nome="Produto genérico" texto={PENDING_DICAS.generico} /></span>
              : <StatusChip tone="warn">Sem vínculo</StatusChip>}</li>
          ))}
        </ul>
      ) : null}
      {pendings.data && pendings.data.items.length > 0 ? (
        <ul className="space-y-2 text-sm" aria-label="Pendências">
          {pendings.data.items.map((p) => (
            <li key={p.id} className="space-y-1 rounded-md border border-border p-2">
              <p><b>{p.title}</b>: {p.effect}{p.detail ? ` ${p.detail}` : ''}</p>
              <PendingActions pending={p} onDone={async () => {
                await client.invalidateQueries({ queryKey: getListChannelPendingsQueryKey().slice(0, 1) })
                await client.invalidateQueries({ queryKey: getGetChannelOrderBySalesOrderQueryKey(salesOrderId) })
              }} />
            </li>
          ))}
        </ul>
      ) : null}
      {/* MKT-00p: a nota no canal (enviada, aceita ou recusada, com "Reenviar nota"). */}
      <ChannelOrderInvoice channelOrderId={o.id} invoice={o.invoice} onDone={async () => {
        await client.invalidateQueries({ queryKey: getGetChannelOrderBySalesOrderQueryKey(salesOrderId) })
        await client.invalidateQueries({ queryKey: getListChannelPendingsQueryKey().slice(0, 1) })
      }} />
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
