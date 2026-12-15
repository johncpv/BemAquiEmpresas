import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import {
  applyGenericProductToChannelOrder, getGetChannelPendingsSummaryQueryKey, getListChannelOrdersQueryKey, getListChannelPendingsQueryKey, markChannelPendingDone,
  markChannelPendingSeen, resendChannelOrderInvoice, retryChannelOrder, useListChannelPendings,
} from '@/api/generated/bemaqui'
import type { ChannelPendingItem } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { BuyerPanel } from './BuyerPanel'
import { OrderLinkPanel } from './OrderLinkPanel'
import {
  actionLabel, AWAITING_CHANNEL, EMPTY_PENDINGS, EMPTY_PENDINGS_ACTION, GENERIC_CONFIRM, PAGE_SIZE, PENDING_DICAS, PENDINGS_DESCRIPTION, PENDINGS_ERROR, PENDINGS_TITLE,
  pendingTone, RESOLVED, shipByText,
  moreText,
} from './pendings'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'

const KIND_FILTERS: { value: string; label: string }[] = [
  { value: '', label: 'Todas as pendências' },
  { value: 'AwaitingLink', label: 'Aguardando vínculo' },
  { value: 'SoldWithoutStock', label: 'Vendido sem saldo' },
  { value: 'SoldBelowMinimum', label: 'Vendido abaixo do mínimo' },
  { value: 'BuyerDataMissing', label: 'Comprador sem documento' },
  { value: 'CartChanged', label: 'Carrinho mudou no canal' },
]

const DICA_BY_KIND: Record<string, string> = { AwaitingLink: PENDING_DICAS.aguardando, SoldWithoutStock: PENDING_DICAS.semSaldo, SoldBelowMinimum: PENDING_DICAS.abaixo }

type Search = { tipo?: string; pagina?: number }

/**
 * Canais de venda → Pendências (MKT-00j2 CA 11 a 13 e 20): cada pendência com o problema, o efeito, o prazo e as saídas, levando direto à tela. Resolvida, a linha
 * some com "Pendência resolvida" anunciado em `aria-live`. A 400 px as linhas viram cartões, com o prazo no topo e a saída principal como botão de 44 px.
 */
export function ChannelPendingsPage() {
  const search = useSearch({ strict: false }) as Search
  const navigate = useNavigate()
  const go = (next: Search) => void navigate({ to: '.', replace: true, search: { ...search, ...next } as never })
  const query = useListChannelPendings({ kind: search.tipo || undefined, page: search.pagina ?? 1, pageSize: PAGE_SIZE })
  const client = useQueryClient()
  const mobile = useMediaQuery(MOBILE)
  const [announce, setAnnounce] = useState('')
  const refresh = async (message?: string) => {
    if (message) setAnnounce(message)
    await Promise.all([
      client.invalidateQueries({ queryKey: getListChannelPendingsQueryKey().slice(0, 1) }),
      client.invalidateQueries({ queryKey: getGetChannelPendingsSummaryQueryKey().slice(0, 1) }),
      client.invalidateQueries({ queryKey: getListChannelOrdersQueryKey().slice(0, 1) }),
    ])
  }

  return (
    <>
      <PageHeading title={PENDINGS_TITLE} description={PENDINGS_DESCRIPTION} />
      <p className="sr-only" aria-live="polite" role="status">{announce}</p>
      <div className="mb-3 flex flex-wrap items-end gap-3">
        <label className="flex flex-col gap-1 text-sm font-semibold">
          Tipo
          <select value={search.tipo ?? ''} onChange={(e) => go({ tipo: e.target.value || undefined, pagina: undefined })} className={input}>
            {KIND_FILTERS.map((f) => <option key={f.value} value={f.value}>{f.label}</option>)}
          </select>
        </label>
      </div>
      {query.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-20" /><Skeleton className="h-20" /><Skeleton className="h-20" /></div> : null}
      {query.isError ? <ErrorState title={PENDINGS_ERROR} message="Confira a conexão; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.items.length === 0 ? (
        <EmptyState title={EMPTY_PENDINGS} action={<Link to="/app/canais/pedidos" className={secondary}>{EMPTY_PENDINGS_ACTION}</Link>} />
      ) : null}
      {query.data && query.data.items.length > 0 ? (
        <>
          <p className="mb-2 text-sm text-muted-foreground tabular-nums">{query.data.total} {query.data.total === 1 ? 'pendência' : 'pendências'}{query.data.more > 0 ? `, ${moreText(query.data.more)}` : ''}</p>
          {mobile
            ? <ul className="space-y-2" aria-label={PENDINGS_TITLE}>{query.data.items.map((p) => <PendingCard key={p.id} pending={p} onDone={refresh} />)}</ul>
            : <PendingsTable items={query.data.items} onDone={refresh} />}
          <Pager page={query.data.page} total={query.data.total} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} />
        </>
      ) : null}
    </>
  )
}

function KindChip({ pending }: { pending: ChannelPendingItem }) {
  return (
    <span className="inline-flex items-center">
      <StatusChip tone={pendingTone(pending.kind, pending.critical)}>{pending.title}</StatusChip>
      {DICA_BY_KIND[pending.kind] ? <Dica nome={pending.title} texto={DICA_BY_KIND[pending.kind]} /> : null}
      {pending.awaitingChannel ? <StatusChip tone="info" className="ml-1">{AWAITING_CHANNEL}</StatusChip> : null}
    </span>
  )
}

function Problem({ pending }: { pending: ChannelPendingItem }) {
  return (
    <div className="space-y-1 text-sm">
      <p>{pending.effect}</p>
      {pending.detail ? <p className="text-muted-foreground">{pending.detail}</p> : null}
      {pending.shortages.length > 0 ? (
        <ul className="list-disc pl-5" aria-label="Faltas por produto">
          {pending.shortages.map((s) => <li key={s.itemId}>{s.description}: faltam <span className="tabular-nums">{s.missing.toLocaleString('pt-BR')}</span></li>)}
        </ul>
      ) : null}
      {pending.amount != null ? <p>Diferença: <span className="tabular-nums font-semibold">{formatMoney(pending.amount)}</span></p> : null}
    </div>
  )
}

function Deadline({ pending }: { pending: ChannelPendingItem }) {
  if (!pending.shipBy) return null
  return <p className={cn('text-sm font-semibold tabular-nums', pending.critical ? 'text-crit-ink' : '')}>{shipByText(pending.shipBy)}</p>
}

function PendingsTable({ items, onDone }: { items: ChannelPendingItem[]; onDone: (message?: string) => Promise<void> }) {
  return (
    <div className="overflow-x-auto rounded-md border border-border">
      <table className="w-full text-sm">
        <thead className="bg-muted text-left text-xs text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2">Pedido</th>
            <th scope="col" className="px-3 py-2">Pendência</th>
            <th scope="col" className="px-3 py-2">Prazo</th>
            <th scope="col" className="px-3 py-2 text-right">Valor</th>
            <th scope="col" className="px-3 py-2">Saídas</th>
          </tr>
        </thead>
        <tbody>
          {items.map((p) => (
            <tr key={p.id} className={cn('border-t border-border align-top', p.critical ? 'border-l-4 border-l-crit' : '')}>
              <td className="px-3 py-2">
                <span className="block font-semibold tabular-nums">{p.externalId}</span>
                <span className="block text-xs text-muted-foreground">{p.channelName} — {p.accountName}</span>
                <span className="block text-xs text-muted-foreground tabular-nums">desde {formatDateTime(p.openedAt)}</span>
              </td>
              <td className="px-3 py-2"><KindChip pending={p} /><Problem pending={p} /></td>
              <td className="px-3 py-2"><Deadline pending={p} /></td>
              <td className="px-3 py-2 text-right tabular-nums">{formatMoney(p.total)}</td>
              <td className="px-3 py-2"><PendingActions pending={p} onDone={onDone} /></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function PendingCard({ pending, onDone }: { pending: ChannelPendingItem; onDone: (message?: string) => Promise<void> }) {
  return (
    <li className={cn('space-y-2 rounded-md border border-border bg-card p-3', pending.critical ? 'border-l-4 border-l-crit' : '')}>
      <Deadline pending={pending} />
      <KindChip pending={pending} />
      <div className="flex items-baseline justify-between gap-2">
        <span className="font-semibold tabular-nums">Pedido {pending.externalId}</span>
        <span className="font-semibold tabular-nums">{formatMoney(pending.total)}</span>
      </div>
      <Problem pending={pending} />
      <PendingActions pending={pending} onDone={onDone} />
    </li>
  )
}

/** As saídas da pendência, na ordem do servidor; a primeira é a principal (botão de 44 px). As que mudam algo exigem `marketplaces.edit`. */
export function PendingActions({ pending, onDone }: { pending: ChannelPendingItem; onDone: (message?: string) => Promise<void> }) {
  const canEdit = useCan('marketplaces.edit')
  const [linking, setLinking] = useState(false)
  const [buyer, setBuyer] = useState(false)
  const [busy, setBusy] = useState(false)
  const run = async (action: () => Promise<unknown>, message: string) => {
    setBusy(true)
    try {
      await action()
      notifySuccess(message)
      await onDone(RESOLVED)
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const shortage = pending.shortages[0]

  return (
    <div className="flex flex-wrap items-center gap-2">
      {pending.actions.map((action, index) => {
        const cls = index === 0 ? primary : secondary
        const label = actionLabel(action, pending.channelName)
        switch (action) {
          case 'link':
            return canEdit ? <button key={action} type="button" className={cls} onClick={() => setLinking(true)}>{label}</button> : null
          case 'use_generic':
            return canEdit ? (
              <ConfirmDialog key={action} verb={label} done="Pedido enviado com o produto genérico" title="Usar o produto genérico?" description={GENERIC_CONFIRM}
                onConfirm={async () => { await applyGenericProductToChannelOrder(pending.channelOrderId); await onDone(RESOLVED) }}
                trigger={<button type="button" className={cls}>{label}</button>} />
            ) : null
          case 'adjust_stock':
            return <Link key={action} to={'/app/estoque/saldos' as never} search={{ q: shortage?.description ?? pending.detail ?? undefined, local: pending.stockLocationId ?? undefined } as never} className={cls}>{label}</Link>
          case 'new_sales_order':
            return <Link key={action} to={'/app/loja/pedidos/novo' as never} className={cls}>{label}</Link>
          case 'buy':
            return <Link key={action} to={'/app/compras/solicitacoes/nova' as never} className={cls}>{label}</Link>
          case 'reserve_other':
            return pending.salesOrderId ? <Link key={action} to={'/app/loja/pedidos/$id' as never} params={{ id: pending.salesOrderId } as never} className={cls}>{label}</Link> : null
          case 'cancel_in_channel':
          case 'send_invoice_in_channel':
            return pending.panelUrl ? <a key={action} href={pending.panelUrl} target="_blank" rel="noopener noreferrer" className={cls}>{label}</a> : null
          case 'done':
            return canEdit && !pending.awaitingChannel
              ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(() => markChannelPendingDone(pending.id), 'Anotado: aguardando o canal confirmar')}>{label}</button>
              : null
          case 'mark_seen':
            return canEdit ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(() => markChannelPendingSeen(pending.id), 'Marcada como vista')}>{label}</button> : null
          case 'view_incidents':
            return <Link key={action} to={'/app/canais/ocorrencias' as never} className={cls}>{label}</Link>
          case 'price_table':
            return <Link key={action} to={'/app/precificacao/politica' as never} className={cls}>{label}</Link>
          case 'complete_buyer':
            return canEdit ? <button key={action} type="button" className={cls} onClick={() => setBuyer(true)}>{label}</button> : null
          case 'retry':
            return canEdit ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(() => retryChannelOrder(pending.channelOrderId), 'Nova tentativa pedida')}>{label}</button> : null
          case 'resend_invoice':
            return canEdit ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(() => resendChannelOrderInvoice(pending.channelOrderId), 'Nota reenviada ao canal')}>{label}</button> : null
          case 'send_external_invoice':
            // MKT-00p3: a nota bloqueada (DIFAL ou sem o módulo fiscal) sai por fora; o XML é enviado na aba Canal do pedido de venda.
            return canEdit && pending.salesOrderId
              ? <Link key={action} to="/app/loja/pedidos/$id" params={{ id: pending.salesOrderId }} search={{ aba: 'canal' } as never} className={cls}>{label}</Link>
              : null
          case 'view_order':
            return pending.salesOrderId
              ? <Link key={action} to="/app/loja/pedidos/$id" params={{ id: pending.salesOrderId }} className={cls}>{label}</Link>
              : <Link key={action} to="/app/canais/pedidos" search={{ conta: pending.accountId } as never} className={cls}>{label}</Link>
          default:
            return null
        }
      })}
      {linking ? <OrderLinkPanel orderId={pending.channelOrderId} accountId={pending.accountId} channelName={pending.channelName} onClose={() => setLinking(false)} onDone={() => onDone(RESOLVED)} /> : null}
      {buyer ? <BuyerPanel orderId={pending.channelOrderId} onClose={() => setBuyer(false)} onDone={() => onDone(RESOLVED)} /> : null}
    </div>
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
