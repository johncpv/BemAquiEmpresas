import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { applyGenericProductToChannelOrder, getListChannelOrdersQueryKey, useGetChannelOrderSettings, useListChannelOrders } from '@/api/generated/bemaqui'
import type { ChannelOrderListItem } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { OrderLinkPanel } from './OrderLinkPanel'
import { AWAITING_LINK, GENERIC_CONFIRM, PENDING_DICAS, shipByText } from './pendings'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * Loja → Pedidos (MKT-00j2 CA 7, A-6): os pedidos do canal "Aguardando vínculo" no topo, junto dos demais, com o prazo e as saídas "Vincular agora" e, com o
 * parâmetro ligado, "Usar produto genérico". Lidos do módulo de canais e compostos na tela (o Vendas não lê tabela de outro módulo). Sem `marketplaces.view`, nada.
 */
export function AwaitingLinkOrders({ channel }: { channel?: string }) {
  const canView = useCan('marketplaces.view')
  const query = useListChannelOrders({ importState: 'MirrorOnly', pendingKind: 'AwaitingLink', pageSize: 50 }, { query: { enabled: canView } })
  if (!canView || !query.data) return null
  const items = query.data.items.filter((o) => !channel || o.channel === channel)
  if (items.length === 0) return null
  return (
    <section aria-label={AWAITING_LINK} className="mb-3">
      <ul className="grid gap-2 md:grid-cols-2 xl:grid-cols-3">{items.map((o) => <AwaitingCard key={o.id} order={o} />)}</ul>
    </section>
  )
}

function AwaitingCard({ order }: { order: ChannelOrderListItem }) {
  const canEdit = useCan('marketplaces.edit')
  const settings = useGetChannelOrderSettings({ query: { enabled: canEdit } })
  const client = useQueryClient()
  const [linking, setLinking] = useState(false)
  const refresh = () => client.invalidateQueries({ queryKey: getListChannelOrdersQueryKey().slice(0, 1) })
  return (
    <li className={cn('space-y-2 rounded-md border border-border bg-card p-3', order.critical ? 'border-l-4 border-l-crit' : 'border-l-4 border-l-warn')}>
      {order.shipBy ? <p className={cn('text-sm font-semibold tabular-nums', order.critical ? 'text-crit-ink' : '')}>{shipByText(order.shipBy)}</p> : null}
      <p className="inline-flex items-center"><StatusChip tone={order.critical ? 'crit' : 'warn'}>{AWAITING_LINK}</StatusChip><Dica nome={AWAITING_LINK} texto={PENDING_DICAS.aguardando} /></p>
      <div className="flex flex-wrap items-start justify-between gap-2">
        <span className="font-semibold tabular-nums">{order.channelName} {order.externalId}</span>
        <span className="text-lg font-semibold"><Money value={Number(order.total)} /></span>
      </div>
      {canEdit ? (
        <div className="flex flex-wrap gap-2">
          <button type="button" className={primary} onClick={() => setLinking(true)}>Vincular agora</button>
          {settings.data?.genericProductEnabled ? (
            <ConfirmDialog verb="Usar produto genérico" done="Pedido enviado com o produto genérico" title="Usar o produto genérico?" description={GENERIC_CONFIRM}
              onConfirm={async () => { await applyGenericProductToChannelOrder(order.id); await refresh() }}
              trigger={<button type="button" className={secondary}>Usar produto genérico</button>} />
          ) : null}
        </div>
      ) : null}
      {linking ? <OrderLinkPanel orderId={order.id} accountId={order.accountId} channelName={order.channelName} onClose={() => setLinking(false)} onDone={async () => { await refresh() }} /> : null}
    </li>
  )
}
