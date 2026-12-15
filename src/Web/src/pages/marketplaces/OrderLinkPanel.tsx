import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { linkChannelOrderLine, useGetChannelOrder, useSearchChannelLinkProducts } from '@/api/generated/bemaqui'
import type { ChannelOrderLineView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { formatMoney } from '@/lib/format'
import { ProductResults, type Picked } from './LinkPanel'
import { unitsError } from './links'
import { VIEW_ORDER } from './pendings'

const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * "Vincular agora" (MKT-00j2 CA 8): as linhas sem vínculo do pedido do canal, cada uma com a busca do produto e a quantidade por unidade vendida. Vinculada a
 * última, o pedido entra sozinho (a reserva passa do pedido do canal ao pedido de venda) e o próximo passo oferecido é "Ver o pedido".
 */
export function OrderLinkPanel({ orderId, accountId, channelName, onClose, onDone }: {
  orderId: string
  accountId: string
  channelName: string
  onClose: () => void
  onDone: () => Promise<void>
}) {
  const order = useGetChannelOrder(orderId)
  const [finished, setFinished] = useState(false)
  const lines = (order.data?.lines ?? []).filter((l) => !l.productId && !l.isGeneric)
  return (
    <SidePanel open onOpenChange={(open) => { if (!open) onClose() }} title="Vincular agora" description={order.data ? `Pedido ${order.data.externalId} · ${channelName}` : undefined} initialFocus="first-field">
      <div className="space-y-4" data-panel-body>
        {order.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-16" /><Skeleton className="h-16" /></div> : null}
        {order.isError ? <ErrorState title="Não foi possível carregar o pedido do canal" message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void order.refetch()} /> : null}
        {finished || (order.data && lines.length === 0) ? (
          <div role="status" className="space-y-2">
            <p className="text-sm font-semibold">Anúncio vinculado. O pedido entra em instantes.</p>
            <Link to="/app/canais/pedidos" search={{ conta: accountId } as never} className={primary}>{VIEW_ORDER}</Link>
          </div>
        ) : null}
        {!finished && order.data ? lines.map((line) => (
          <LineLink key={line.lineNumber} orderId={orderId} line={line} onLinked={async (still) => {
            await order.refetch()
            if (still === 0) {
              setFinished(true)
              await onDone()
            }
          }} />
        )) : null}
      </div>
    </SidePanel>
  )
}

function LineLink({ orderId, line, onLinked }: { orderId: string; line: ChannelOrderLineView; onLinked: (stillUnlinked: number) => Promise<void> }) {
  const [term, setTerm] = useState('')
  const [search, setSearch] = useState('')
  const [picked, setPicked] = useState<Picked | null>(null)
  const [units, setUnits] = useState('1')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const products = useSearchChannelLinkProducts({ q: search }, { query: { enabled: search.length >= 2 } })
  const unitsProblem = unitsError(units)
  const save = async () => {
    if (!picked || unitsProblem) return
    setSaving(true)
    setError(null)
    try {
      const result = await linkChannelOrderLine(orderId, { listingExternalId: line.listingExternalId, variationExternalId: line.variationExternalId ?? null, productId: picked.productId, unitsPerSale: units.trim() })
      notifySuccess('Anúncio vinculado')
      await onLinked(result.stillUnlinked)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível vincular. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <section className="space-y-2 rounded-md border border-border p-3" aria-label={`Linha ${line.lineNumber}`}>
      <p className="text-sm"><b>{line.title ?? 'Anúncio'}</b> · <span className="tabular-nums">{line.quantity.toLocaleString('pt-BR')} × {formatMoney(line.unitPrice)}</span></p>
      <p className="text-xs text-muted-foreground">Anúncio <span className="tabular-nums">{line.listingExternalId}</span>{line.variationExternalId ? ` · variação ${line.variationExternalId}` : ''}</p>
      <form role="search" className="space-y-2" onSubmit={(e) => { e.preventDefault(); setSearch(term.trim()) }}>
        <label className="flex flex-col gap-1 text-sm font-semibold">
          Produto (código, nome ou código de barras)
          <input type="search" value={term} maxLength={80} onChange={(e) => setTerm(e.target.value)} className={input} />
        </label>
        <button type="submit" className={secondary} disabled={term.trim().length < 2}>Buscar produto</button>
      </form>
      {search.length >= 2 ? <ProductResults query={products} pickedId={picked?.productId} onPick={setPicked} /> : null}
      <label className="flex flex-col gap-1 text-sm font-semibold">
        Quantidade por unidade vendida
        <input inputMode="numeric" value={units} maxLength={9} onChange={(e) => setUnits(e.target.value)} aria-invalid={!!unitsProblem} className={input} />
      </label>
      {unitsProblem ? <p className="text-xs text-crit-ink">{unitsProblem}</p> : null}
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      <button type="button" className={primary} disabled={!picked || !!unitsProblem || saving} onClick={() => void save()}>Vincular</button>
    </section>
  )
}
