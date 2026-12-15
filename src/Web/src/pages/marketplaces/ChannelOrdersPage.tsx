import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { fetchChannelOrder, getListChannelOrdersQueryKey, retryChannelOrder, useListChannelAccounts, useListChannelOrders } from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ChannelOrderListItem } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime, formatMoney } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { accountTitle } from './channels'
import { StageBar, StageOrders } from './ChannelOrderStages'
import { STAGES, type StageId } from './invoices'
import { CHANNEL_FULFILLMENT_EFFECT, GENERIC_LINE } from './pendings'
import {
  CANCEL_SALES_ORDER, CANCELLED_IN_CHANNEL, channelBadge, channelStatusLabel, EMPTY_ACTION, EMPTY_ORDERS, FETCH_ORDER, IMPORT_FILTERS, importLook, ORDER_DICAS, ORDERS_ERROR, ORDERS_TITLE,
  orderNumber, PAGE_SIZE, PAID_IN_CHANNEL, RETRY,
} from './orders'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'

type Search = { conta?: string; situacao?: string; pagina?: number; etapa?: string }

/**
 * Canais de venda → Pedidos (MKT-00j1 CA 14 e 20): o que veio do canal (número, situação lá, valor, "Pago no canal") e a situação da importação com texto e ícone,
 * "Buscar pedido" pelo número do canal e "Tentar de novo" no que não virou pedido de venda. Nenhum pedido relido some: o que ficou só no espelho aparece com o
 * motivo. No celular (e a 400 px) as linhas viram cartões, com a situação no topo.
 */
export function ChannelOrdersPage() {
  const search = useSearch({ strict: false }) as Search
  const navigate = useNavigate()
  const accounts = useListChannelAccounts()
  const go = (next: Search) => void navigate({ to: '.', replace: true, search: { ...search, ...next } as never })

  if (accounts.isPending) return <><PageHeading title={ORDERS_TITLE} /><Loading /></>
  if (accounts.isError || !accounts.data) return <><PageHeading title={ORDERS_TITLE} /><ErrorState title={ORDERS_ERROR} message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void accounts.refetch()} /></>
  if (accounts.data.length === 0) {
    return (
      <>
        <PageHeading title={ORDERS_TITLE} />
        <EmptyState title="Conecte uma conta para ver os pedidos do canal." action={<Link to="/app/canais/contas" className={secondary}>Conectar conta</Link>} />
      </>
    )
  }

  const chosen = accounts.data.find((a) => a.id === search.conta) ?? accounts.data.find((a) => a.status === 'Connected') ?? accounts.data[0]
  // MKT-00p CA 3: a etapa (A separar, Emitir nota, Aguardando o canal, Imprimir etiqueta) filtra a mesma lista; sem etapa, a lista da importação.
  const stage = STAGES.find((s) => s.id === search.etapa)?.id as StageId | undefined
  return (
    <>
      <PageHeading title={ORDERS_TITLE}
        description={<span className="inline-flex items-center">Os pedidos que chegaram do canal de venda e o que aconteceu com cada um aqui.<Dica nome="Só no espelho" texto={ORDER_DICAS.espelho} /></span>} />
      <div className="mb-3 flex flex-wrap items-end gap-3">
        <AccountPicker accounts={accounts.data} value={chosen.id} onChange={(id) => go({ conta: id, pagina: undefined })} />
        {stage ? null : <label className="flex flex-col gap-1 text-sm font-semibold">
          Situação da importação
          <select value={search.situacao ?? ''} onChange={(e) => go({ situacao: e.target.value || undefined, pagina: undefined })} className={input}>
            {IMPORT_FILTERS.map((f) => <option key={f.value} value={f.value}>{f.label}</option>)}
          </select>
        </label>}
      </div>
      <StageBar accountId={chosen.id} value={stage} onChange={(next) => go({ etapa: next, pagina: undefined, situacao: undefined })} />
      {stage
        ? <StageOrders key={chosen.id + stage} accountId={chosen.id} stage={stage} page={search.pagina ?? 1} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} />
        : <OrdersView key={chosen.id} account={chosen} state={search.situacao ?? ''} page={search.pagina ?? 1} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} />}
    </>
  )
}

function Loading() {
  return <div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-12" /><Skeleton className="h-12" /></div>
}

function AccountPicker({ accounts, value, onChange }: { accounts: ChannelAccountSummary[]; value: string; onChange: (id: string) => void }) {
  if (accounts.length < 2) return null
  return (
    <label className="flex min-w-64 flex-col gap-1 text-sm font-semibold">
      Conta
      <select value={value} onChange={(e) => onChange(e.target.value)} className={input}>
        {accounts.map((a) => <option key={a.id} value={a.id}>{accountTitle(a)}</option>)}
      </select>
    </label>
  )
}

/** A lista de uma conta, com "Buscar pedido" (só com `marketplaces.edit`) e a paginação do servidor. */
export function OrdersView({ account, state, page, onPage }: { account: ChannelAccountSummary; state: string; page: number; onPage: (page: number) => void }) {
  const query = useListChannelOrders({ accountId: account.id, importState: state || undefined, page, pageSize: PAGE_SIZE })
  const client = useQueryClient()
  const canEdit = useCan('marketplaces.edit')
  const mobile = useMediaQuery(MOBILE)
  const refresh = () => client.invalidateQueries({ queryKey: getListChannelOrdersQueryKey().slice(0, 1) })

  return (
    <>
      {canEdit && account.status === 'Connected' ? <FetchOrder accountId={account.id} onDone={refresh} /> : null}
      {query.isPending ? <Loading /> : null}
      {query.isError ? <ErrorState title={ORDERS_ERROR} message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.items.length === 0 ? (
        <EmptyState title={EMPTY_ORDERS}
          action={<Link to="/app/canais/contas/$id" params={{ id: account.id }} search={{ aba: 'parametros' } as never} className={primary}>{EMPTY_ACTION}</Link>} />
      ) : null}
      {query.data && query.data.items.length > 0 ? (
        <>
          {mobile
            ? <ul className="space-y-2" aria-label={ORDERS_TITLE}>{query.data.items.map((o) => <OrderCard key={o.id} order={o} canEdit={canEdit} onDone={refresh} />)}</ul>
            : <OrdersTable items={query.data.items} canEdit={canEdit} onDone={refresh} />}
          <Pager page={query.data.page} total={query.data.total} onPage={onPage} />
        </>
      ) : null}
    </>
  )
}

function FetchOrder({ accountId, onDone }: { accountId: string; onDone: () => Promise<void> }) {
  const [number, setNumber] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const submit = async () => {
    setBusy(true)
    setError(undefined)
    try {
      await fetchChannelOrder(accountId, { number: number.trim() })
      notifySuccess('Pedido buscado: ele aparece na lista em instantes')
      setNumber('')
      await onDone()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível buscar o pedido. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <form className="mb-4 flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); void submit() }} noValidate>
      <label className="flex flex-col gap-1 text-sm font-semibold">
        Número do pedido no canal
        <input value={number} onChange={(e) => setNumber(e.target.value)} className={input} inputMode="numeric" aria-invalid={!!error} />
      </label>
      <button type="submit" className={secondary} disabled={busy || !number.trim()}>{FETCH_ORDER}</button>
      {error ? <p role="alert" className="w-full text-sm text-crit-ink">{error}</p> : null}
    </form>
  )
}

function ImportChip({ order }: { order: ChannelOrderListItem }) {
  const look = importLook(order.importState, order.reasons, order.pendingKinds)
  return (
    <span className="inline-flex flex-wrap items-center gap-1">
      <StatusChip tone={look.tone}><look.Icon aria-hidden="true" className="size-4" />{look.label}</StatusChip>
      {order.fulfillment === 'Channel' ? <StatusChip tone="info">{CHANNEL_FULFILLMENT_EFFECT}</StatusChip> : null}
      {order.cartSize > 1 ? <StatusChip tone="neutral">Carrinho com {order.cartSize} pedidos</StatusChip> : null}
      {order.hasGenericLine ? <StatusChip tone="info">{GENERIC_LINE}</StatusChip> : null}
    </span>
  )
}

/** MKT-01e CA 23: o selo do canal com o número ("ML 2000012345678"), que quebra linha a 400 px; sem sigla, só o número. */
function OrderNumber({ order }: { order: ChannelOrderListItem }) {
  const badge = channelBadge(order)
  return badge ? <StatusChip tone="neutral"><span className="break-all tabular-nums">{badge}</span></StatusChip> : <>{orderNumber(order)}</>
}

function RetryButton({ order, onDone }: { order: ChannelOrderListItem; onDone: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  if (!order.canRetry) return null
  const retry = async () => {
    setBusy(true)
    try {
      await retryChannelOrder(order.id)
      notifySuccess('Nova tentativa pedida')
      await onDone()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível tentar de novo. Tente mais tarde.')
    } finally {
      setBusy(false)
    }
  }
  return <button type="button" className={secondary} disabled={busy} onClick={() => void retry()}>{RETRY}</button>
}

function SalesOrderLink({ order }: { order: ChannelOrderListItem }) {
  if (!order.salesOrderId) return null
  // Revisão M2: cancelado no canal depois de importado; o sistema não cancela sozinho (mexe no estoque), leva a pessoa ao pedido de venda.
  const cancel = order.pendingKinds.includes(CANCELLED_IN_CHANNEL)
  return <Link to="/app/loja/pedidos/$id" params={{ id: order.salesOrderId }} className="text-sm font-semibold text-primary">{cancel ? CANCEL_SALES_ORDER : 'Abrir o pedido'}</Link>
}

function OrdersTable({ items, canEdit, onDone }: { items: ChannelOrderListItem[]; canEdit: boolean; onDone: () => Promise<void> }) {
  return (
    <div className="overflow-x-auto rounded-md border border-border">
      <table className="w-full text-sm">
        <thead className="bg-muted text-left text-xs text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2">Pedido</th>
            <th scope="col" className="px-3 py-2">Data</th>
            <th scope="col" className="px-3 py-2">No canal</th>
            <th scope="col" className="px-3 py-2 text-right">Valor</th>
            <th scope="col" className="px-3 py-2">Importação</th>
            <th scope="col" className="px-3 py-2"><span className="sr-only">Ações</span></th>
          </tr>
        </thead>
        <tbody>
          {items.map((o) => (
            <tr key={o.id} className="border-t border-border">
              <td className="px-3 py-2 font-semibold tabular-nums"><OrderNumber order={o} /></td>
              <td className="px-3 py-2 tabular-nums">{formatDateTime(o.orderedAt)}</td>
              <td className="px-3 py-2">{channelStatusLabel(o.status)}{o.paidInChannel ? <span className="block text-xs text-muted-foreground">{PAID_IN_CHANNEL}</span> : null}</td>
              <td className="px-3 py-2 text-right tabular-nums">{formatMoney(o.total)}</td>
              <td className="px-3 py-2"><ImportChip order={o} /></td>
              <td className="px-3 py-2"><div className="flex flex-wrap items-center gap-2"><SalesOrderLink order={o} />{canEdit ? <RetryButton order={o} onDone={onDone} /> : null}</div></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function OrderCard({ order, canEdit, onDone }: { order: ChannelOrderListItem; canEdit: boolean; onDone: () => Promise<void> }) {
  return (
    <li className="space-y-2 rounded-md border border-border bg-card p-3">
      <ImportChip order={order} />
      <div className="flex items-baseline justify-between gap-2">
        <span className="min-w-0 font-semibold tabular-nums">{channelBadge(order) ? <OrderNumber order={order} /> : `Pedido ${orderNumber(order)}`}</span>
        <span className="font-semibold tabular-nums">{formatMoney(order.total)}</span>
      </div>
      <p className="text-sm text-muted-foreground">
        {channelStatusLabel(order.status)}{order.paidInChannel ? ` · ${PAID_IN_CHANNEL}` : ''} · <span className="tabular-nums">{formatDateTime(order.orderedAt)}</span>
      </p>
      <div className="flex flex-wrap items-center gap-2"><SalesOrderLink order={order} />{canEdit ? <RetryButton order={order} onDone={onDone} /> : null}</div>
    </li>
  )
}

function Pager({ page, total, onPage }: { page: number; total: number; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE))
  if (pages < 2) return null
  return (
    <nav className="mt-3 flex items-center gap-2 text-sm" aria-label="Páginas">
      <button type="button" className={secondary} disabled={page <= 1} onClick={() => onPage(page - 1)}>Anterior</button>
      <span className="tabular-nums">Página {page} de {pages}</span>
      <button type="button" className={secondary} disabled={page >= pages} onClick={() => onPage(page + 1)}>Próxima</button>
    </nav>
  )
}
