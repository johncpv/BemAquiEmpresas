import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getGetChannelOrderStagesQueryKey, getListChannelOrdersByStageQueryKey, issueChannelOrderInvoices, previewChannelOrderInvoices, useGetChannelOrderStages,
  useListChannelOrdersByStage,
} from '@/api/generated/bemaqui'
import type { ChannelInvoiceIssueResult, ChannelInvoicePreview, ChannelOrderListItem } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifyError } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import {
  ALL_STAGES, DESKTOP_ONLY, INVOICE_DICAS, INVOICE_EMPTY, issueAllLabel, issueEffect, issueSummary, issueVerb, outcomeLabel, PREVIEW_ERROR, STAGE_EMPTY, STAGES, STAGES_ERROR,
  type StageId,
} from './invoices'
import { channelStatusLabel, PAGE_SIZE } from './orders'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Etapas da lista de pedidos do canal (MKT-00p CA 3): "A separar", "Emitir nota (N)", "Aguardando o canal aceitar a nota (N)" e "Imprimir etiqueta", com a
 * contagem do servidor. "Todos" volta à lista da importação. Uma fila só: não existe tela separada.
 */
export function StageBar({ accountId, value, onChange }: { accountId: string; value?: StageId; onChange: (stage?: StageId) => void }) {
  const counts = useGetChannelOrderStages({ accountId })
  if (counts.isPending) return <Skeleton className="mb-3 h-11" />
  if (counts.isError || !counts.data) {
    return <p role="alert" className="mb-3 text-sm text-crit-ink">{STAGES_ERROR}. <button type="button" className="font-semibold underline" onClick={() => void counts.refetch()}>Tentar de novo</button></p>
  }
  const data = counts.data
  const chip = (active: boolean) => cn('inline-flex min-h-11 items-center gap-1 rounded-md border px-3 py-2 text-sm font-semibold',
    active ? 'border-primary bg-primary text-primary-foreground' : 'border-border bg-card')
  return (
    <div role="group" aria-label="Etapas" className="mb-3 flex flex-wrap items-center gap-2">
      <button type="button" aria-pressed={!value} className={chip(!value)} onClick={() => onChange(undefined)}>{ALL_STAGES}</button>
      {STAGES.map((s) => (
        <button key={s.id} type="button" aria-pressed={value === s.id} className={chip(value === s.id)} onClick={() => onChange(s.id)}>
          {s.label} <span className="tabular-nums">({data[s.key]})</span>
        </button>
      ))}
      <Dica nome="Aguardando o canal aceitar a nota" texto={INVOICE_DICAS.aguardando} />
    </div>
  )
}

/** Os pedidos de uma etapa, por "Despachar até"; em "Emitir nota", a seleção e "Emitir todas (N)" (só com `fiscal.create`, no computador). */
export function StageOrders({ accountId, stage, page, onPage }: { accountId: string; stage: StageId; page: number; onPage: (page: number) => void }) {
  const query = useListChannelOrdersByStage({ stage, accountId, page, pageSize: PAGE_SIZE })
  const client = useQueryClient()
  const mobile = useMediaQuery(MOBILE)
  const canIssue = useCan('fiscal.create')
  const [selected, setSelected] = useState<string[]>([])
  const issuing = stage === 'ToInvoice' && canIssue
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getListChannelOrdersByStageQueryKey().slice(0, 1) })
    await client.invalidateQueries({ queryKey: getGetChannelOrderStagesQueryKey().slice(0, 1) })
  }

  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-12" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="Não foi possível carregar os pedidos" message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
  }
  const items = query.data.items
  if (items.length === 0) return <EmptyState title={stage === 'ToInvoice' ? INVOICE_EMPTY : STAGE_EMPTY} />

  const chosen = selected.filter((id) => items.some((i) => i.id === id))
  const ids = chosen.length > 0 ? chosen : items.map((i) => i.id)
  const toggle = (id: string) => setSelected((s) => (s.includes(id) ? s.filter((x) => x !== id) : [...s, id]))
  return (
    <>
      {issuing ? (
        mobile
          ? <p className="mb-3 text-sm text-muted-foreground">{issueAllLabel(ids.length, chosen.length > 0)}: {DESKTOP_ONLY}</p>
          : <IssueAll ids={ids} selected={chosen.length > 0} onDone={async () => { setSelected([]); await refresh() }} />
      ) : null}
      <ul className="space-y-2" aria-label="Pedidos da etapa">
        {items.map((o) => <StageRow key={o.id} order={o} selectable={issuing && !mobile} checked={chosen.includes(o.id)} onToggle={() => toggle(o.id)} />)}
      </ul>
      <StagePager page={query.data.page} total={query.data.total} onPage={onPage} />
    </>
  )
}

function StageRow({ order, selectable, checked, onToggle }: { order: ChannelOrderListItem; selectable: boolean; checked: boolean; onToggle: () => void }) {
  return (
    <li className={cn('flex flex-wrap items-center gap-3 rounded-md border border-border bg-card p-3', order.critical ? 'border-l-4 border-l-crit' : '')}>
      {selectable ? (
        <input type="checkbox" className="size-5" checked={checked} onChange={onToggle} aria-label={`Marcar o pedido ${order.externalId}`} />
      ) : null}
      <span className="font-semibold tabular-nums">Pedido {order.externalId}</span>
      <span className="text-sm text-muted-foreground">{channelStatusLabel(order.status)}</span>
      {order.shipBy ? <span className="text-sm tabular-nums">Despachar até {formatDateTime(order.shipBy)}</span> : null}
      <span className="ml-auto font-semibold tabular-nums">{formatMoney(order.total)}</span>
      {order.salesOrderId ? <Link to="/app/loja/pedidos/$id" params={{ id: order.salesOrderId }} className="text-sm font-semibold text-primary">Abrir o pedido</Link> : null}
    </li>
  )
}

/**
 * "Emitir todas (N)" (CA 5 a 8): a prévia do Fiscal sem emitir nada, uma confirmação para o conjunto com o efeito e o botão "Emitir N notas", e o resultado de
 * cada nota anunciado em `aria-live`. As que não saem ficam separadas, cada uma com o motivo e o que fazer.
 */
export function IssueAll({ ids, selected, onDone }: { ids: string[]; selected: boolean; onDone: () => Promise<void> }) {
  const [preview, setPreview] = useState<ChannelInvoicePreview>()
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<ChannelInvoiceIssueResult>()
  const open = async () => {
    setBusy(true)
    setResult(undefined)
    try {
      setPreview(await previewChannelOrderInvoices({ orderIds: ids }))
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : PREVIEW_ERROR)
    } finally {
      setBusy(false)
    }
  }
  const ready = preview?.items.filter((i) => i.ok) ?? []
  const refused = preview?.items.filter((i) => !i.ok) ?? []
  const issue = async () => {
    const done = await issueChannelOrderInvoices({ items: ready.map((i) => ({ orderId: i.channelOrderId, invoiceId: i.invoiceId!, version: i.version })) })
    setResult(done)
    setPreview(undefined)
    await onDone()
  }
  return (
    <div className="mb-3 space-y-2">
      <button type="button" className={primary} disabled={busy || ids.length === 0} onClick={() => void open()}>{issueAllLabel(ids.length, selected)}</button>
      {preview ? (
        <ConfirmDialog open onOpenChange={(o) => { if (!o) setPreview(undefined) }} size="lg" title="Emitir as notas fiscais?" verb={issueVerb(ready.length)}
          done="Emissão concluída" description={issueEffect(ready.length, preview.readyTotal)} onConfirm={issue}
          preconditions={[
            ...(preview.stopped ? [{ ok: false, text: preview.stopReason ?? 'O emissor não está pronto.' }] : []),
            ...(ready.length === 0 && !preview.stopped ? [{ ok: false, text: 'Nenhuma nota sai deste conjunto.' }] : []),
          ]}
          impactList={{
            label: 'Vão sair',
            items: ready.map((i) => ({ key: i.channelOrderId, primary: `Pedido ${i.externalId}`, secondary: formatMoney(i.total) })),
            refused: refused.map((i) => ({ key: i.channelOrderId, primary: `Pedido ${i.externalId}`, reason: i.action ? `${i.reason ?? ''}: ${i.action}` : (i.reason ?? '') })),
            total: <>Total: {formatMoney(preview.readyTotal)}</>,
          }} />
      ) : null}
      <div role="status" aria-live="polite">
        {result ? <IssueResultView result={result} /> : null}
      </div>
    </div>
  )
}

function IssueResultView({ result }: { result: ChannelInvoiceIssueResult }) {
  const problems = result.items.filter((i) => i.outcome !== 'Authorized')
  return (
    <div className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <p className="font-semibold">{issueSummary(result.authorized, result.processing, result.failed, result.stopped, result.stopReason)}</p>
      {problems.length > 0 ? (
        <ul className="space-y-1" aria-label="Notas com problema">
          {problems.map((i) => (
            <li key={i.channelOrderId} className="flex flex-wrap items-center gap-2">
              <StatusChip tone={i.outcome === 'Processing' ? 'info' : 'crit'}>{outcomeLabel(i.outcome)}</StatusChip>
              <span className="tabular-nums">Pedido {i.externalId}</span>: {i.message}
            </li>
          ))}
        </ul>
      ) : null}
      {result.authorized > 0 ? <p className="text-muted-foreground">Próximo passo: as notas vão sozinhas ao canal; acompanhe em &quot;Aguardando o canal aceitar a nota&quot;.</p> : null}
    </div>
  )
}

function StagePager({ page, total, onPage }: { page: number; total: number; onPage: (page: number) => void }) {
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
