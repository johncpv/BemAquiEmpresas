import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import {
  completeChannelIncidentTask, completeChannelOrderTask, confirmChannelOrderCancellation, getGetChannelOrderIncidentsQueryKey, getListChannelIncidentsQueryKey, getListChannelPendingsQueryKey,
  markChannelPendingDone, useListChannelIncidents,
} from '@/api/generated/bemaqui'
import type { ChannelIncidentActionResult, ChannelIncidentRow } from '@/api/generated/model'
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
import {
  CONFIRM_CANCEL_DONE, CONFIRM_CANCEL_EFFECT, CONFIRM_CANCEL_TITLE, CONFIRM_CANCEL_VERB, deadlineLook, deadlineStripe, EMPTY_INCIDENTS_ACTION, emptyText, INCIDENT_DICAS, INCIDENT_VIEWS, incidentActionLabel, INCIDENTS_DESCRIPTION, INCIDENTS_ERROR,
  INCIDENTS_ERROR_HINT, INCIDENTS_PAGE_SIZE, INCIDENTS_TITLE, nextStepLabel, respondByText, situationLabel, TASK_DONE,
} from './incidents'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

type Search = { visao?: 'open' | 'waiting' | 'resolved'; pagina?: number; conta?: string }

/**
 * Canais de venda → Ocorrências (MKT-00k1 CA 13 a 17 e 22): reclamações, devoluções, mediações e estornos do canal e as tarefas dos pedidos cancelados lá, com
 * o tipo, a situação, o prazo (faixa vermelha "Atrasada", âmbar "Vence hoje", sempre com texto), o valor e a saída. A 400 px as linhas viram cartões com o
 * prazo e a situação no topo. Concluída a tarefa, o próximo passo: "Ver repasses" (com valor) ou "Voltar para a fila".
 */
export function ChannelIncidentsPage() {
  const search = useSearch({ strict: false }) as Search
  const navigate = useNavigate()
  const go = (next: Search) => void navigate({ to: '.', replace: true, search: { ...search, ...next } as never })
  const view = search.visao ?? 'open'
  const query = useListChannelIncidents({ view, accountId: search.conta, page: search.pagina ?? 1, pageSize: INCIDENTS_PAGE_SIZE })
  const mobile = useMediaQuery(MOBILE)
  const [announce, setAnnounce] = useState('')
  const [next, setNext] = useState<ChannelIncidentActionResult | null>(null)
  const client = useQueryClient()
  const refresh = async (result?: ChannelIncidentActionResult) => {
    if (result) {
      setAnnounce(TASK_DONE)
      setNext(result)
    }
    await Promise.all([
      client.invalidateQueries({ queryKey: getListChannelIncidentsQueryKey().slice(0, 1) }),
      client.invalidateQueries({ queryKey: getListChannelPendingsQueryKey().slice(0, 1) }),
    ])
  }

  return (
    <>
      <PageHeading title={INCIDENTS_TITLE} description={INCIDENTS_DESCRIPTION} />
      <p className="sr-only" aria-live="polite" role="status">{announce}</p>
      <div className="mb-3 flex flex-wrap items-center gap-2" role="group" aria-label="Filtro das ocorrências">
        {INCIDENT_VIEWS.map((v) => (
          <button key={v.value} type="button" aria-pressed={view === v.value} onClick={() => { setNext(null); go({ visao: v.value === 'open' ? undefined : v.value, pagina: undefined }) }}
            className={cn(secondary, view === v.value ? 'border-primary text-primary' : '')}>{v.label}</button>
        ))}
        <Dica nome="Ocorrência" texto={INCIDENT_DICAS.ocorrencia} />
      </div>
      {next ? <NextStep step={next.nextStep} salesOrderId={next.row.salesOrderId} onBack={() => setNext(null)} /> : null}
      {query.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-20" /><Skeleton className="h-20" /><Skeleton className="h-20" /></div> : null}
      {query.isError ? <ErrorState title={INCIDENTS_ERROR} message={INCIDENTS_ERROR_HINT} onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.items.length === 0 ? (
        <EmptyState title={emptyText(view)} action={<Link to="/app/canais/pedidos" className={secondary}>{EMPTY_INCIDENTS_ACTION}</Link>} />
      ) : null}
      {query.data && query.data.items.length > 0 ? (
        <>
          <p className="mb-2 text-sm text-muted-foreground tabular-nums">{query.data.total} {query.data.total === 1 ? 'ocorrência' : 'ocorrências'}</p>
          {mobile
            ? <ul className="space-y-2" aria-label={INCIDENTS_TITLE}>{query.data.items.map((r) => <IncidentCard key={r.id} row={r} onDone={refresh} />)}</ul>
            : <IncidentsTable items={query.data.items} onDone={refresh} />}
          <Pager page={query.data.page} total={query.data.total} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} />
        </>
      ) : null}
    </>
  )
}

/** Concluída a tarefa: "Ver repasses" quando houver valor; "Ver o pedido" depois de confirmar o cancelamento; senão "Voltar para a fila". */
export function NextStep({ step, salesOrderId, onBack }: { step: string; salesOrderId?: string | null; onBack: () => void }) {
  return (
    <div role="status" className="mb-3 flex flex-wrap items-center gap-2 rounded-md border border-border bg-card p-3 text-sm">
      <span className="font-semibold">{TASK_DONE}.</span>
      {step === 'view_payouts'
        ? <Link to={'/app/financeiro/receber' as never} className={primary}>{nextStepLabel(step)}</Link>
        : step === 'view_order' && salesOrderId
          ? <Link to="/app/loja/pedidos/$id" params={{ id: salesOrderId }} className={primary}>{nextStepLabel(step)}</Link>
          : <button type="button" className={primary} onClick={onBack}>{nextStepLabel(step)}</button>}
    </div>
  )
}

export function KindChip({ row }: { row: ChannelIncidentRow }) {
  const isInvoice = row.kind === 'CancelOrReturnInvoice'
  return (
    <span className="inline-flex flex-wrap items-center gap-1">
      <StatusChip tone={row.open ? (row.restricted ? 'info' : 'warn') : 'ok'}>{row.title}</StatusChip>
      {isInvoice ? <Dica nome="Cancelar ou devolver a nota" texto={INCIDENT_DICAS.nota} /> : null}
      <span className="text-xs text-muted-foreground">{situationLabel(row)}</span>
    </span>
  )
}

export function Deadline({ row }: { row: ChannelIncidentRow }) {
  const look = deadlineLook(row.deadlineState)
  if (row.deadlineText) {
    return <p className={cn('text-sm font-semibold', look?.tone === 'crit' ? 'text-crit-ink' : '')}>{row.deadlineText}{look ? <> <StatusChip tone={look.tone}>{look.label}</StatusChip></> : null}</p>
  }
  if (!row.deadline) return null
  return <p className="text-sm font-semibold tabular-nums">{respondByText(row.deadline)}{look ? <> <StatusChip tone={look.tone}>{look.label}</StatusChip></> : null}</p>
}

export function Detail({ row }: { row: ChannelIncidentRow }) {
  return (
    <div className="space-y-1 text-sm">
      {row.notice ? <p className={row.restricted ? 'font-semibold' : 'text-muted-foreground'}>{row.notice}</p> : null}
      {/* MKT-01i: o nome em português vem do conector do canal; sem ele, o código. */}
      {row.reasonCode ? <p className="text-xs text-muted-foreground">Motivo no canal: {row.reasonName ? row.reasonName : <span className="font-mono">{row.reasonCode}</span>}</p> : null}
      {row.outcome ? <p className="text-xs text-muted-foreground">{row.open ? 'Andamento' : 'Resultado'}: {row.outcomeName ? row.outcomeName : <span className="font-mono">{row.outcome}</span>}</p> : null}
      {row.doneAt ? <p className="text-xs text-muted-foreground tabular-nums">Concluída em {formatDateTime(row.doneAt)}</p> : null}
    </div>
  )
}

function IncidentsTable({ items, onDone }: { items: ChannelIncidentRow[]; onDone: (result?: ChannelIncidentActionResult) => Promise<void> }) {
  return (
    <div className="overflow-x-auto rounded-md border border-border">
      <table className="w-full text-sm">
        <thead className="bg-muted text-left text-xs text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2">Pedido</th>
            <th scope="col" className="px-3 py-2">Ocorrência</th>
            <th scope="col" className="px-3 py-2">Prazo</th>
            <th scope="col" className="px-3 py-2 text-right">Valor</th>
            <th scope="col" className="px-3 py-2">Saídas</th>
          </tr>
        </thead>
        <tbody>
          {items.map((r) => (
            <tr key={r.id} className={cn('border-t border-border align-top', deadlineStripe(r.deadlineState))}>
              <td className="px-3 py-2">
                <span className="block font-semibold tabular-nums">{r.externalOrderId}</span>
                <span className="block text-xs text-muted-foreground">{r.channelName} — {r.accountName}</span>
                <span className="block text-xs text-muted-foreground tabular-nums">desde {formatDateTime(r.openedAt)}</span>
              </td>
              <td className="px-3 py-2"><KindChip row={r} /><Detail row={r} /></td>
              <td className="px-3 py-2"><Deadline row={r} /></td>
              <td className="px-3 py-2 text-right tabular-nums">{r.amount != null ? formatMoney(r.amount) : '—'}</td>
              <td className="px-3 py-2"><IncidentActions row={r} onDone={onDone} /></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function IncidentCard({ row, onDone }: { row: ChannelIncidentRow; onDone: (result?: ChannelIncidentActionResult) => Promise<void> }) {
  return (
    <li className={cn('space-y-2 rounded-md border border-border bg-card p-3', deadlineStripe(row.deadlineState))}>
      <Deadline row={row} />
      <KindChip row={row} />
      <div className="flex items-baseline justify-between gap-2">
        <span className="font-semibold tabular-nums">Pedido {row.externalOrderId}</span>
        {row.amount != null ? <span className="font-semibold tabular-nums">{formatMoney(row.amount)}</span> : null}
      </div>
      <Detail row={row} />
      <IncidentActions row={row} onDone={onDone} />
    </li>
  )
}

/**
 * As saídas da linha, na ordem do servidor; a primeira é a principal. "Cancelar a nota" e "Emitir nota de devolução" levam ao Fiscal (a nota nunca é cancelada
 * aqui); "Responder no …" e "Cancelar no …" abrem o painel do canal; concluir só grava quem e quando. As que mudam algo exigem `marketplaces.edit`.
 */
export function IncidentActions({ row, onDone }: { row: ChannelIncidentRow; onDone: (result?: ChannelIncidentActionResult) => Promise<void> }) {
  const canEdit = useCan('marketplaces.edit')
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  const run = async (action: () => Promise<ChannelIncidentActionResult | undefined>, message: string) => {
    setBusy(true)
    try {
      const result = await action()
      notifySuccess(message)
      await client.invalidateQueries({ queryKey: getGetChannelOrderIncidentsQueryKey(row.channelOrderId) })
      await onDone(result)
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const complete = () => (row.source === 'task' ? completeChannelOrderTask(row.id) : completeChannelIncidentTask(row.id))

  return (
    <div className="flex flex-wrap items-center gap-2">
      {row.actions.map((action, index) => {
        const cls = index === 0 ? primary : secondary
        const label = incidentActionLabel(action, row.channelName)
        switch (action) {
          case 'cancel_invoice':
          case 'return_invoice':
            return row.invoiceId
              ? <Link key={action} to={'/app/fiscal/saida/$id' as never} params={{ id: row.invoiceId } as never} className={cls}>{label}</Link>
              : <Link key={action} to={'/app/fiscal/saida' as never} className={cls}>{label}</Link>
          case 'respond_in_channel':
          case 'cancel_in_channel':
            return row.panelUrl ? <a key={action} href={row.panelUrl} target="_blank" rel="noopener noreferrer" className={cls}>{label}</a> : null
          case 'done':
            if (!canEdit) return null
            return row.source === 'task'
              ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(async () => { await markChannelPendingDone(row.id); return undefined }, 'Anotado: aguardando o canal confirmar')}>{label}</button>
              : <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(complete, 'Anotado: quem e quando ficam gravados')}>{label}</button>
          case 'register_return':
            // MKT-00k2: leva à devolução de venda do pedido, com as linhas marcadas; a tarefa fecha sozinha quando a devolução é concluída.
            return row.salesOrderId ? <Link key={action} to={'/app/loja/pedidos/$id/devolucao' as never} params={{ id: row.salesOrderId } as never} search={{ ocorrencia: row.id } as never} className={cls}>{label}</Link> : null
          case 'mark_received':
            return canEdit ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(complete, 'Devolução marcada como recebida')}>{label}</button> : null
          case 'mark_resolved':
            return canEdit ? <button key={action} type="button" className={cls} disabled={busy} onClick={() => void run(complete, 'Marcada como resolvida')}>{label}</button> : null
          case 'confirm_cancel':
            return canEdit ? (
              <ConfirmDialog key={action} verb={CONFIRM_CANCEL_VERB} done={CONFIRM_CANCEL_DONE} title={CONFIRM_CANCEL_TITLE} description={CONFIRM_CANCEL_EFFECT}
                trigger={<button type="button" className={cls} disabled={busy}>{label}</button>}
                onConfirm={async () => {
                  const result = await confirmChannelOrderCancellation(row.id)
                  await client.invalidateQueries({ queryKey: getGetChannelOrderIncidentsQueryKey(row.channelOrderId) })
                  await onDone(result)
                }} />
            ) : null
          case 'view_order':
            return row.salesOrderId ? <Link key={action} to="/app/loja/pedidos/$id" params={{ id: row.salesOrderId }} className={cls}>{label}</Link> : null
          default:
            return null
        }
      })}
    </div>
  )
}

function Pager({ page, total, onPage }: { page: number; total: number; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / INCIDENTS_PAGE_SIZE))
  if (pages < 2) return null
  return (
    <nav className="mt-3 flex items-center gap-2 text-sm" aria-label="Páginas">
      <button type="button" className={secondary} disabled={page <= 1} onClick={() => onPage(page - 1)}>Anterior</button>
      <span className="tabular-nums">Página {page} de {pages}</span>
      <button type="button" className={secondary} disabled={page >= pages} onClick={() => onPage(page + 1)}>Próxima</button>
    </nav>
  )
}
