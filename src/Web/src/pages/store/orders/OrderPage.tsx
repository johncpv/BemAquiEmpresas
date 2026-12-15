import { Link, useNavigate, useParams } from '@tanstack/react-router'
import { ArrowLeft, Copy, Share2 } from 'lucide-react'
import { useState, Suspense } from 'react'
import { approveSalesOrderPriceFloor, getGetSalesOrderQueryKey, requestSalesOrderPriceFloorApproval, useGetSalesOrder } from '@/api/generated/bemaqui'
import type { SalesOrderDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useQueryClient } from '@tanstack/react-query'
import { RecordHistory } from '@/components/history/RecordHistory'
import { Money } from '@/components/ui/money'
import { BelowMinimumChip, MinimumPrice, PriceFloorBanner } from '@/components/ui/price-floor'
import { StageIndicator } from '@/components/ui/stage-indicator'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { UrlTabs } from '@/components/ui/url-tabs'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { CancelOrderDialog, ChargeDialog, ConfirmOrderDialog, DeliverDialog, PaymentDialog, PickDialog, PickingList, RefundDialog, ReopenDialog, SaleLink, ShipDialog } from './OrderDialogs'
import { cancelsWithRefund, externalBadge, externalPriceNotes, externalPrimary, fulfillmentAction, ORDER_DICAS, ORIGIN_LABEL, orderShortages, PROBLEMS, SHIPPING_METHOD, shipByState, statusChip, timelineLabel } from './orders'
import { OrderInvoiceTab } from './OrderInvoiceTab'
import { OrderReturnsTab } from './OrderReturnsTab'
import { SalesOrderTermsTab } from '@/components/terms/DocumentTermsTabs'
import { ChannelOrderSummary } from '@/pages/marketplaces/ChannelOrderSummary'
import { ChannelOrderIncidents } from '@/pages/marketplaces/lazy'

const STAGES = ['Rascunho', 'Aberto', 'Aguardando pagamento', 'Pago', 'Separado', 'Faturado', 'Enviado', 'Entregue']
const STAGE_INDEX: Record<string, number> = { Draft: 0, Open: 1, AwaitingPayment: 2, Paid: 3, Picked: 4, Invoiced: 5, Shipped: 6, Delivered: 7, Cancelled: 0 }
const qty = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 4 })
const dateTime = (iso: string) => new Date(iso).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })

type DialogName = 'invoice' | 'confirm' | 'charge' | 'pay' | 'cancel' | 'reopen' | 'refund' | 'pick' | 'ship' | 'deliver' | 'counter' | null

function Items({ order }: { order: SalesOrderDetail }) {
  return (
    <div className="overflow-x-auto rounded-md border border-border">
      <table className="w-full text-sm">
        <caption className="sr-only">Itens do pedido {order.number}</caption>
        <thead className="bg-muted text-left">
          <tr>
            <th className="p-2">Item</th><th className="p-2 text-right">Qtd.</th>
            <th className="p-2 text-right">Reservado<Dica nome="Reservado" texto={ORDER_DICAS.reservado} /></th>
            <th className="p-2 text-right">Preço</th><th className="p-2 text-right">Desconto</th><th className="p-2 text-right">Total</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-border">
          {order.lines.map((l) => (
            <tr key={l.id}>
              <td className="p-2">{l.description}{l.priceListName ? <span className="block text-xs text-muted-foreground">Tabela {l.priceListName}</span> : null}</td>
              <td className="p-2 text-right tabular-nums">{qty(Number(l.quantity))} {l.unitCode}</td>
              <td className={Number(l.reserved) < Number(l.quantity) && (order.status === 'Open' || order.status === 'AwaitingPayment') ? 'p-2 text-right font-semibold text-crit-ink tabular-nums' : 'p-2 text-right tabular-nums'}>{qty(Number(l.reserved))}</td>
              <td className="p-2 text-right"><Money value={Number(l.unitPrice)} />{l.minimumPrice != null ? <span className="block"><MinimumPrice value={Number(l.minimumPrice)} /></span> : null}{l.belowMinimum && !order.external ? <span className="block"><BelowMinimumChip minimum={l.minimumPrice == null ? null : Number(l.minimumPrice)} /></span> : null}
                {order.external ? externalPriceNotes(Number(l.unitPrice), l.listPrice == null ? null : Number(l.listPrice), l.minimumPrice == null ? null : Number(l.minimumPrice))
                  .map((n) => <span key={n} className="block text-xs text-muted-foreground">{n}</span>) : null}</td>
              <td className="p-2 text-right">{Number(l.discount) ? <Money value={Number(l.discount)} /> : '—'}</td>
              <td className="p-2 text-right"><Money value={Number(l.total)} /></td>
            </tr>
          ))}
        </tbody>
        <tfoot className="border-t-2 border-border">
          {Number(order.orderDiscount) ? <tr><td className="p-2" colSpan={5}>Desconto do pedido</td><td className="p-2 text-right"><Money value={-Number(order.orderDiscount)} /></td></tr> : null}
          {Number(order.shippingAmount ?? 0) ? <tr><td className="p-2" colSpan={5}>Frete<Dica nome="Frete" texto={ORDER_DICAS.frete} /></td><td className="p-2 text-right"><Money value={Number(order.shippingAmount)} /></td></tr> : null}
          <tr className="font-semibold"><td className="p-2" colSpan={5}>Total</td><td className="p-2 text-right"><Money value={Number(order.total)} /></td></tr>
        </tfoot>
      </table>
    </div>
  )
}

/**
 * MKT-00i2: bloco Envio do pedido de canal: frete, forma de envio, "Despachar até" (faixa vermelha "Atrasado", âmbar "Vence hoje", sempre com texto), cidade e UF
 * (o endereço completo é dado pessoal e não sai na tela), "Vendido sem saldo" com as faltas por produto e "Enviado pelo canal". Vazio com o texto de cada caso.
 */
export function Shipping({ order, now }: { order: SalesOrderDetail; now?: Date }) {
  const d = order.delivery
  if (!d) return null
  const due = shipByState(d.shipBy, order.status, now, d.withoutStockMovement)
  const shortages = d.soldWithoutStock ? orderShortages(order.status, order.lines) : []
  const band = due?.tone === 'crit' ? 'border-l-4 border-l-crit' : due?.tone === 'warn' ? 'border-l-4 border-l-warn' : ''
  const place = [d.city, d.state].filter(Boolean).join(' / ')
  return (
    <section aria-label="Envio" className={'mb-4 rounded-md border border-border bg-card p-4 text-sm ' + band}>
      <h2 className="mb-2 font-semibold">Envio</h2>
      {d.withoutStockMovement ? <p className="mb-2"><StatusChip tone="info">Enviado pelo canal: não baixa o seu estoque</StatusChip><Dica nome="Enviado pelo canal" texto={ORDER_DICAS.enviadoPeloCanal} /></p> : null}
      <dl className="grid gap-2 sm:grid-cols-2 lg:grid-cols-4">
        <div><dt className="text-muted-foreground">Frete<Dica nome="Frete" texto={ORDER_DICAS.frete} /></dt><dd>{Number(d.shippingAmount) ? <Money value={Number(d.shippingAmount)} /> : 'Sem frete'}
          {d.shippingAboveItems ? <span className="block"><StatusChip tone="warn">Frete acima do valor dos itens</StatusChip><Dica nome="Frete acima do valor dos itens" texto={ORDER_DICAS.freteAcima} /></span> : null}</dd></div>
        <div><dt className="text-muted-foreground">Forma de envio</dt><dd>{d.shippingMethod ? SHIPPING_METHOD[d.shippingMethod] ?? d.shippingMethod : 'Não informada'}</dd></div>
        <div>
          <dt className="text-muted-foreground">Despachar até<Dica nome="Despachar até" texto={ORDER_DICAS.despacharAte} /></dt>
          <dd>{d.shipBy ? <><span className="tabular-nums">{dateTime(d.shipBy)}</span>{due && due.tone !== 'neutral' ? <> <StatusChip tone={due.tone}>{due.label}</StatusChip></> : null}</> : d.withoutStockMovement ? 'Acompanhe no canal' : 'Não informado'}</dd>
        </div>
        <div><dt className="text-muted-foreground">Entrega</dt><dd>{place || (d.hasAddress ? 'Endereço guardado no pedido' : 'A fonte não informou o endereço de entrega')}</dd></div>
      </dl>
      {d.soldWithoutStock ? (
        <div id="faltas" tabIndex={-1} className="mt-3">
          <StatusChip tone="warn">Vendido sem saldo</StatusChip><Dica nome="Vendido sem saldo" texto={ORDER_DICAS.semSaldo} />
          {shortages.length > 0 ? (
            <ul className="mt-1 list-disc pl-5" aria-label="O que falta">
              {shortages.map((s) => <li key={s.description}>Falta <span className="tabular-nums">{qty(s.missing)}</span> {s.unitCode} de {s.description}</li>)}
            </ul>
          ) : <p className="mt-1 text-muted-foreground">Nada falta agora: o estoque já cobre o pedido.</p>}
        </div>
      ) : null}
    </section>
  )
}

const SLIP_STATUS: Record<string, string> = {
  Requested: 'Solicitado ao Inter', Issued: 'Emitido', Failed: 'Falhou', Paid: 'Pago', PaidPendingReview: 'Pagamento em conferência', Cancelled: 'Cancelado', Expired: 'Vencido',
}

function Charge({ order }: { order: SalesOrderDetail }) {
  const [copied, setCopied] = useState(false)
  const charge = order.charge
  if (!charge && order.external) return <p className="text-sm text-muted-foreground">Pedido pago fora do sistema: o pagamento é no canal de venda, sem cobrança do ERP.</p>
  if (!charge) return <p className="text-sm text-muted-foreground">Este pedido ainda não tem cobrança. {order.status === 'Open' ? 'Use "Gerar cobrança" no topo.' : ''}</p>
  const slip = charge.slip
  const copy = async () => {
    if (!slip?.pixCopyPaste) return
    await navigator.clipboard?.writeText(slip.pixCopyPaste)
    setCopied(true)
  }

  const share = async () => {
    if (!slip?.digitableLine) return
    const text = `Pedido ${order.number}: ${slip.digitableLine}${slip.pixCopyPaste ? `\nPix copia e cola: ${slip.pixCopyPaste}` : ''}`
    if (navigator.share) await navigator.share({ title: `Boleto do pedido ${order.number}`, text }).catch(() => undefined)
    else await navigator.clipboard?.writeText(text)
  }

  return (
    <div className="space-y-3 text-sm">
      <dl className="grid gap-2 rounded-md border border-border bg-card p-3 sm:grid-cols-2">
        <div><dt className="text-muted-foreground">Título</dt><dd className="tabular-nums">{charge.receivableNumber}</dd></div>
        <div><dt className="text-muted-foreground">Valor</dt><dd><Money value={Number(charge.amount)} /></dd></div>
        <div><dt className="text-muted-foreground">Situação do boleto</dt><dd>{slip ? <StatusChip tone={slip.status === 'Paid' ? 'ok' : slip.status === 'Failed' || slip.status === 'PaidPendingReview' ? 'warn' : 'info'}>{SLIP_STATUS[slip.status] ?? slip.status}</StatusChip> : 'Sem boleto'}</dd></div>
        <div><dt className="text-muted-foreground">Vencimento</dt><dd>{slip ? formatDate(slip.dueDate) : charge.dueDate ? formatDate(charge.dueDate) : '—'}</dd></div>
        {charge.refundedAt ? <div className="sm:col-span-2"><StatusChip tone="info">Valor devolvido</StatusChip> em {dateTime(charge.refundedAt)}</div> : null}
      </dl>
      {slip?.failureReason ? <p role="alert" className="text-crit-ink">{slip.failureReason}</p> : null}
      {slip?.digitableLine ? (
        <div className="space-y-2">
          <p><span className="block text-muted-foreground">Linha digitável</span><span className="break-all font-mono">{slip.digitableLine}</span></p>
          {slip.pixCopyPaste ? <p><span className="block text-muted-foreground">Pix copia e cola</span><span className="block break-all font-mono text-xs">{slip.pixCopyPaste}</span></p> : null}
          <div className="flex flex-wrap gap-2">
            {slip.pixCopyPaste ? <button type="button" onClick={() => void copy()} className="inline-flex min-h-11 items-center gap-1 rounded-md border border-border px-3 font-semibold"><Copy aria-hidden="true" className="size-4" />Copiar Pix</button> : null}
            <button type="button" onClick={() => void share()} className="inline-flex min-h-11 items-center gap-1 rounded-md border border-border px-3 font-semibold"><Share2 aria-hidden="true" className="size-4" />Compartilhar boleto</button>
            <span aria-live="polite" className="self-center text-ok-ink">{copied ? 'Copiado' : ''}</span>
          </div>
        </div>
      ) : slip?.status === 'Requested' ? <p className="text-muted-foreground">Boleto solicitado ao Inter. Assim que o banco confirmar, a linha digitável e o Pix aparecem aqui.</p> : null}
    </div>
  )
}

/**
 * Aba Entrega (VND-02b-1): forma, rastreio, datas e o motivo de seguir sem nota. Vazio (pago e não separado): "Nada separado ainda." com "Separar";
 * bloqueado por falta, o motivo e o que fazer.
 */
export function Delivery({ order, canEdit, onPick }: { order: SalesOrderDetail; canEdit: boolean; onPick: () => void }) {
  const f = order.fulfillment
  if (!f?.pickedAt) {
    if (order.status !== 'Paid') return <p className="text-sm text-muted-foreground">A entrega começa depois do pagamento: o pedido pago é separado, enviado e entregue.</p>
    return (
      <div className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
        <p className="font-semibold">Nada separado ainda. Separe o pedido para começar.</p>
        {f?.pickBlockedReason ? <p role="alert" className="text-crit-ink">{f.pickBlockedReason}</p> : null}
        {canEdit ? <button type="button" onClick={onPick} className="min-h-11 rounded-md bg-primary px-3 font-semibold text-primary-foreground">Separar</button> : null}
      </div>
    )
  }

  return (
    <div className="space-y-3 text-sm">
      <dl className="grid gap-2 rounded-md border border-border bg-card p-3 sm:grid-cols-2">
        <div><dt className="text-muted-foreground">Forma</dt><dd>{f.shippingMethod ? SHIPPING_METHOD[f.shippingMethod] ?? f.shippingMethod : 'Ainda não informada'}</dd></div>
        <div><dt className="text-muted-foreground">Código de rastreio<Dica nome="Código de rastreio" texto={ORDER_DICAS.rastreio} /></dt><dd className="break-all font-mono">{f.trackingCode ?? '—'}</dd></div>
        <div><dt className="text-muted-foreground">Separado em</dt><dd className="tabular-nums">{dateTime(f.pickedAt)}</dd></div>
        <div><dt className="text-muted-foreground">Enviado em</dt><dd className="tabular-nums">{f.shippedAt ? dateTime(f.shippedAt) : '—'}</dd></div>
        <div><dt className="text-muted-foreground">Entregue em</dt><dd className="tabular-nums">{f.deliveredAt ? dateTime(f.deliveredAt) : '—'}</dd></div>
        {f.withoutInvoiceReason ? <div><dt className="text-muted-foreground">Motivo de seguir sem nota</dt><dd>{f.withoutInvoiceReason}</dd></div> : null}
      </dl>
      <PickingList order={order} />
    </div>
  )
}

function Timeline({ order }: { order: SalesOrderDetail }) {
  return (
    <ol className="space-y-2" aria-label="Linha do tempo do pedido">
      {order.timeline.map((t, i) => (
        <li key={`${t.at}-${i}`} className="flex gap-3 rounded-md border border-border bg-card p-3 text-sm">
          <span className="w-24 flex-none text-xs text-muted-foreground tabular-nums">{dateTime(t.at)}</span>
          <span className="min-w-0 flex-1">
            <b className="block">{timelineLabel(t.action)}</b>
            <span className="text-muted-foreground">{t.actor}{t.reason ? ` · ${t.reason}` : ''}</span>
          </span>
          <StatusChip tone={statusChip(t.toStatus).tone}>{statusChip(t.toStatus).label}</StatusChip>
        </li>
      ))}
    </ol>
  )
}

/**
 * Pedido de venda (VND-02a e VND-02b-1): cabeçalho com o indicador de etapa e o próximo passo em destaque (a 400 px, fixo no rodapé: Confirmar, Cobrar,
 * Registrar pagamento, Separar, Informar envio, Confirmar entrega), faixa de problema com a ação, abas Itens, Cobrança, Entrega, Linha do tempo e Trilha; link para a venda depois de pago. 404 "Pedido não encontrado." e conflito com "Recarregar".
 */
export function OrderPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetSalesOrder(id)
  const client = useQueryClient()
  const canCreate = useCan('sales.create')
  const canEdit = useCan('sales.edit')
  const canApprove = useCan('sales.approve')
  const canSeeChannel = useCan('marketplaces.view')
  const [dialog, setDialog] = useState<DialogName>(null)
  const navigate = useNavigate()
  const back = <Link to={'/app/loja/pedidos' as never} className="inline-flex items-center gap-1 text-sm font-semibold text-primary"><ArrowLeft aria-hidden="true" className="size-4" />Pedidos</Link>
  if (query.isPending) return <><PageHeading title="Pedido" />{back}<Skeleton className="mt-4 h-64" /></>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return (
      <>
        <PageHeading title="Pedido" />
        {back}
        <ErrorState title={notFound ? 'Pedido não encontrado.' : 'Não foi possível abrir o pedido.'} message={notFound ? 'Volte para pedidos e procure pelo número.' : 'Tente de novo em instantes.'}
          onRetry={notFound ? undefined : () => void query.refetch()} />
      </>
    )
  }

  const o = query.data
  const done = (next: SalesOrderDetail) => {
    client.setQueryData(getGetSalesOrderQueryKey(o.id), next)
    void client.invalidateQueries({ predicate: (q) => String(q.queryKey[0]).startsWith('/api/v1/sales/orders') })
    setDialog(null)
  }

  const chip = statusChip(o.status)
  // VND-02b-2: "Emitir nota" depende da permissão do Fiscal (vem em invoice.canIssue), não de sales.edit; "Enviar sem nota" exige sales.approve (canShipWithoutInvoice).
  const action = fulfillmentAction(o.status, o.invoice)
  const fulfillment = action && (action.dialog === 'invoice' || canEdit) ? action : null
  // MKT-00i1: pago fora não tem cobrança nem "Registrar pagamento" (o pagamento foi lá); pago, segue a entrega e a nota como os outros.
  const external = o.external ?? null
  // MKT-00i2: no pedido de canal com falta, o próximo passo é "Ver o que falta" (as faltas no bloco Envio); sem falta, "Separar" como sempre.
  const shortages = o.delivery?.soldWithoutStock ? orderShortages(o.status, o.lines) : []
  const seeShortage = external != null && shortages.length > 0 && ['Open', 'Paid'].includes(o.status)
  const primary: { verb: string; dialog: Exclude<DialogName, null> } | null = external ? externalPrimary(o.status, fulfillment) : o.status === 'Draft' && canCreate ? { verb: 'Confirmar pedido', dialog: 'confirm' }
    : o.status === 'Open' && canEdit ? { verb: 'Gerar cobrança', dialog: 'charge' }
      : (o.status === 'Open' || o.status === 'AwaitingPayment') && canApprove ? { verb: 'Registrar pagamento', dialog: 'pay' } : fulfillment
  const refund = cancelsWithRefund(o.status)
  // O pedido de canal é cancelado pelo canal (MKT-00k1); a API recusa com 409 external_order_cancel_in_channel.
  const canCancel = !external && (refund ? canApprove : canEdit) && !['Cancelled', 'Shipped', 'Delivered', 'Invoiced'].includes(o.status)
  const refresh = () => void client.invalidateQueries({ queryKey: getGetSalesOrderQueryKey(o.id) })
  const openInvoice = () => { if (o.invoice?.invoiceId) void navigate({ to: '/app/fiscal/saida/$id', params: { id: o.invoice.invoiceId } } as never) }
  const props = { order: o, onDone: done, onOpenChange: (open: boolean) => { if (!open) setDialog(null) } }

  return (
    <div className="pb-20 sm:pb-0">
      <PageHeading title={`Pedido ${o.number}`} description={`${o.customerName} · ${ORIGIN_LABEL[o.origin] ?? o.origin}${o.sourceAppName ? ` (${o.sourceAppName})` : ''}`} />
      {back}
      <section className="my-4 grid gap-3 rounded-md border border-border bg-card p-4 text-sm sm:grid-cols-2 lg:grid-cols-4">
        <div className="sm:col-span-2"><StageIndicator stages={STAGES} current={STAGE_INDEX[o.status] ?? 0} showLabel /></div>
        <div><span className="block text-muted-foreground">Situação</span><StatusChip tone={chip.tone}>{chip.label}</StatusChip></div>
        <div><span className="block text-muted-foreground">Total</span><span className="text-lg font-semibold"><Money value={Number(o.total)} /></span></div>
        {o.holdUntil && (o.status === 'Open' || o.status === 'AwaitingPayment') ? <div className="sm:col-span-2"><span className="text-muted-foreground">Reserva até </span><span className="tabular-nums">{dateTime(o.holdUntil)}</span><Dica nome="Prazo da reserva" texto={ORDER_DICAS.prazo} /></div> : null}
        {external ? (
          <div className="sm:col-span-2">
            <StatusChip tone="info">{externalBadge(external.source, external.number)}</StatusChip>{' '}
            {external.paid ? <span>Pago no canal{external.paidAt ? <> em <span className="tabular-nums">{dateTime(external.paidAt)}</span></> : null}</span> : <span className="text-warn-ink">Aguardando o pagamento no canal</span>}
            <Dica nome="Pedido pago fora" texto={ORDER_DICAS.pagoFora} />
            {external.belowMinimum ? <span className="block"><StatusChip tone="warn">Vendido abaixo do mínimo</StatusChip></span> : null}
          </div>
        ) : null}
        {o.appLabel ? <div className="sm:col-span-2"><StatusChip tone="info">{o.appLabel}</StatusChip><Dica nome="Pedido de aplicativo" texto={ORDER_DICAS.conecta} /></div> : null}
        {o.saleId ? <div><SaleLink saleId={o.saleId} /></div> : null}
        {o.cancelReason ? <div className="sm:col-span-4"><StatusChip tone="neutral">Cancelado</StatusChip> {o.cancelReason}</div> : null}
      </section>
      <Shipping order={o} />
      {o.problems.filter((p) => p !== 'BelowMinimum').map((p) => (
        <div key={p} role="status" className={PROBLEMS[p]?.tone === 'crit' ? 'mb-3 rounded-md border border-crit-soft bg-crit-soft px-3 py-2 text-sm text-crit-ink' : 'mb-3 rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink'}>
          <b>{PROBLEMS[p]?.label ?? p}.</b> {PROBLEMS[p]?.text}
          {p === 'PaidAfterCancel' ? <Dica nome="Pago depois de cancelado" texto={ORDER_DICAS.pagoDepois} /> : null}
          {p === 'PaidAfterCancel' && canApprove ? (
            <span className="mt-2 flex flex-wrap gap-2">
              <button type="button" onClick={() => setDialog('reopen')} className="min-h-11 rounded-md bg-primary px-3 font-semibold text-primary-foreground">Reabrir pedido</button>
              <button type="button" onClick={() => setDialog('refund')} className="min-h-11 rounded-md border border-border bg-card px-3 font-semibold text-foreground">Devolver o valor</button>
            </span>
          ) : null}
        </div>
      ))}
      {/* PRC-04: abaixo do mínimo, o próximo passo é pedir ou dar a aprovação; o vendedor segue editando. */}
      {o.status === 'Draft' || o.priceFloor?.approvedBy ? (
        <PriceFloorBanner floor={o.priceFloor} canEdit={canEdit} canApprove={canApprove}
          onRequest={async () => done(await requestSalesOrderPriceFloorApproval(o.id, { version: o.version }))}
          onApprove={async () => done(await approveSalesOrderPriceFloor(o.id, { version: o.version }))} />
      ) : null}
      <div className="mb-4 flex flex-wrap gap-2">
        {seeShortage ? (
          <button type="button" onClick={() => document.getElementById('faltas')?.focus()}
            className="fixed inset-x-4 bottom-20 z-20 min-h-12 rounded-md bg-primary px-4 text-sm font-semibold text-primary-foreground shadow sm:static sm:min-h-11">Ver o que falta</button>
        ) : primary ? (
          <button type="button" onClick={() => (primary.dialog === 'invoice' ? openInvoice() : setDialog(primary.dialog))}
            className="fixed inset-x-4 bottom-20 z-20 min-h-12 rounded-md bg-primary px-4 text-sm font-semibold text-primary-foreground shadow sm:static sm:min-h-11">{primary.verb}</button>
        ) : null}
        {(o.status === 'Invoiced' && canEdit) || (o.status === 'Picked' && canEdit && o.invoice?.canShipWithoutInvoice) ? <button type="button" onClick={() => setDialog('counter')} className="min-h-11 rounded-md border border-border px-3 text-sm font-semibold">{o.status === 'Picked' ? 'Entregar sem nota' : 'Entregar no balcão'}</button> : null}
        {o.status === 'Picked' && primary?.dialog === 'invoice' && canEdit && o.invoice?.canShipWithoutInvoice ? <button type="button" onClick={() => setDialog('ship')} className="min-h-11 rounded-md border border-border px-3 text-sm font-semibold">Enviar sem nota</button> : null}
        {o.status === 'Open' && canApprove && !external && primary?.dialog !== 'pay' ? <button type="button" onClick={() => setDialog('pay')} className="min-h-11 rounded-md border border-border px-3 text-sm font-semibold">Registrar pagamento</button> : null}
        {/* MKT-00k2: devolução de venda do pedido pago fora e enviado (sem caixa e sem dinheiro); o não enviado se cancela (revisão A1). */}
        {external && o.saleId && canApprove && (o.status === 'Shipped' || o.status === 'Delivered' || (o.delivery?.withoutStockMovement && o.status !== 'Cancelled')) ? <Link to={'/app/loja/pedidos/$id/devolucao' as never} params={{ id: o.id } as never} className="inline-flex min-h-11 items-center rounded-md border border-border px-3 text-sm font-semibold">Registrar devolução</Link> : null}
        {canCancel ? <button type="button" onClick={() => setDialog('cancel')} className="min-h-11 rounded-md border border-border px-3 text-sm font-semibold text-crit-ink">{refund ? 'Cancelar pedido e estornar venda' : 'Cancelar pedido'}</button> : null}
      </div>
      <UrlTabs label="Seções do pedido" fallback="itens" tabs={[
        { id: 'itens', label: 'Itens', content: <Items order={o} /> },
        { id: 'cobranca', label: 'Cobrança', content: <Charge order={o} /> },
        { id: 'nota', label: 'Nota', content: <OrderInvoiceTab order={o} onChanged={refresh} /> },
        { id: 'entrega', label: 'Entrega', content: <Delivery order={o} canEdit={canEdit} onPick={() => setDialog('pick')} /> },
        // MKT-00j1: o Resumo do que veio do canal, só no pedido importado de um canal de venda.
        ...(o.origin === 'Marketplace' && canSeeChannel ? [{ id: 'canal', label: 'Canal', content: <ChannelOrderSummary salesOrderId={o.id} /> }] : []),
        // MKT-00k1: ocorrências e tarefas do pedido do canal (reclamação, devolução, nota a cancelar ou devolver) e o que o sistema fez sozinho.
        ...(o.origin === 'Marketplace' && canSeeChannel ? [{ id: 'ocorrencias', label: 'Ocorrências', content: <Suspense fallback={null}><ChannelOrderIncidents salesOrderId={o.id} /></Suspense> }] : []),
        // MKT-00k2: devoluções do pedido pago fora (as concluídas e a em registro).
        ...(external ? [{ id: 'devolucoes', label: 'Devoluções', content: <OrderReturnsTab orderId={o.id} /> }] : []),
        // COM-10b: termos do pedido (editáveis no rascunho; congelados na confirmação).
        { id: 'termos', label: 'Termos', content: <SalesOrderTermsTab orderId={o.id} onSaved={() => client.invalidateQueries({ queryKey: getGetSalesOrderQueryKey(o.id) })} /> },
        { id: 'linha-do-tempo', label: 'Linha do tempo', content: <Timeline order={o} /> },
        { id: 'trilha', label: 'Trilha', content: <RecordHistory entity="SalesOrder" id={o.id} /> },
      ]} />
      <ConfirmOrderDialog {...props} open={dialog === 'confirm'} />
      <ChargeDialog {...props} open={dialog === 'charge'} />
      <PaymentDialog {...props} open={dialog === 'pay'} />
      <CancelOrderDialog {...props} open={dialog === 'cancel'} />
      <ReopenDialog {...props} open={dialog === 'reopen'} />
      <RefundDialog {...props} open={dialog === 'refund'} />
      <PickDialog {...props} open={dialog === 'pick'} />
      <ShipDialog {...props} open={dialog === 'ship'} />
      <DeliverDialog {...props} open={dialog === 'deliver'} atCounter={false} />
      <DeliverDialog {...props} open={dialog === 'counter'} atCounter />
    </div>
  )
}
