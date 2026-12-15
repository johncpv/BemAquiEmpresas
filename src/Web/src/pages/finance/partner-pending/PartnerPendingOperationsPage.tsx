import { useQueryClient } from '@tanstack/react-query'
import { Link, useSearch } from '@tanstack/react-router'
import { useMemo, useState } from 'react'
import {
  approvePartnerPendingOperation,
  approvePartnerPendingOperationsBatch,
  getListPartnerPendingOperationsQueryKey,
  rejectPartnerPendingOperation,
  useListPartnerPendingOperations,
} from '@/api/generated/bemaqui'
import type { PartnerPendingBatchItem, PartnerPendingOperationRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime, formatMoney } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { batchSummary, EMPTY_TEXT, MAX_NOTE, REJECT_CODES, rejectError, remainingText, selectable, STATUS_FILTERS, statusTone } from './partner-pending'

const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

const QUEUE_DICA = 'Operações que o aplicativo parceiro pediu (baixa, cancelamento ou redução de valor) e que passaram do teto de baixas automáticas do dia. Enquanto aguardam, o título não muda e a régua de cobrança fica pausada.'

/**
 * Financeiro → Baixas de aplicativos (INT-18 CA 8, 9 e 18): a fila das operações dos aplicativos parceiros que passaram do teto do dia. Aprovar (uma ou em lote,
 * com o código do 2FA pedido pelo cliente HTTP) executa a operação como o aplicativo pediu; recusar pede o motivo que vai ao aplicativo e o texto interno.
 * `finance.approve`; quem alterou o teto do aplicativo nas últimas 24 h não aprova operação dele (segregação, conferida no servidor).
 */
export function PartnerPendingOperationsPage() {
  const search = useSearch({ strict: false }) as { aplicativo?: string }
  const [status, setStatus] = useState('pending_approval')
  const [clientId, setClientId] = useState(search.aplicativo ?? '')
  const params = { status, ...(clientId ? { clientId } : {}) }
  const query = useListPartnerPendingOperations(params, { query: { retry: false } })
  const client = useQueryClient()
  const [selected, setSelected] = useState<string[]>([])
  const [message, setMessage] = useState<{ text: string; failures: PartnerPendingBatchItem[] } | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: getListPartnerPendingOperationsQueryKey() })

  const rows = useMemo(() => query.data ?? [], [query.data])
  const apps = useMemo(() => [...new Map(rows.map((r) => [r.clientId, r.appName])).entries()], [rows])
  const pendingIds = selectable(rows)
  const chosen = selected.filter((id) => pendingIds.includes(id))
  const total = rows.filter((r) => chosen.includes(r.id)).reduce((sum, r) => sum + r.amount, 0)

  let body
  if (query.isPending) body = <Skeleton className="h-48" />
  else if (query.isError) {
    const forbidden = query.error instanceof ApiError && query.error.status === 403
    body = <ErrorState message={forbidden ? 'Só quem aprova em Caixa e pagamentos vê a fila.' : 'Confira a conexão e tente de novo.'} onRetry={() => void query.refetch()} />
  } else if (rows.length === 0) {
    body = (
      <EmptyState title={status === 'pending_approval' ? EMPTY_TEXT : 'Nenhuma operação nesta situação.'}
        description="Quando um aplicativo parceiro passar do teto de baixas automáticas do dia, a operação aparece aqui para aprovar ou recusar."
        action={<Link to="/app/configuracoes/integracoes/aplicativos" className={primary + ' inline-flex items-center'}>Ver os aplicativos</Link>} />
    )
  } else {
    body = <OperationsTable rows={rows} selected={chosen} onSelect={setSelected} onDecided={(m) => { setMessage(m); void refresh() }} />
  }

  return (
    <>
      <PageHeading title="Financeiro: Baixas de aplicativos" description="Operações dos aplicativos parceiros que passaram do teto do dia e aguardam aprovação." />
      <div className="mb-3 flex flex-wrap items-end gap-3 text-sm">
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">Situação</span>
          <select value={status} onChange={(e) => { setStatus(e.target.value); setSelected([]) }} className="min-h-11 rounded-md border border-input bg-background px-2 py-1.5">
            {STATUS_FILTERS.map((f) => <option key={f.value} value={f.value}>{f.label}</option>)}
          </select>
        </label>
        {apps.length > 1 || clientId ? (
          <label className="flex flex-col gap-1">
            <span className="text-xs text-muted-foreground">Aplicativo</span>
            <select value={clientId} onChange={(e) => { setClientId(e.target.value); setSelected([]) }} className="min-h-11 rounded-md border border-input bg-background px-2 py-1.5">
              <option value="">Todos</option>
              {apps.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
              {clientId && !apps.some(([id]) => id === clientId) ? <option value={clientId}>{clientId}</option> : null}
            </select>
          </label>
        ) : null}
        <Dica nome="Baixas de aplicativos" texto={QUEUE_DICA} />
        {chosen.length > 0 ? (
          <BatchApprove ids={chosen} total={total} onDone={(m) => { setMessage(m); setSelected([]); void refresh() }} />
        ) : null}
      </div>
      {message ? (
        <div role="status" className="mb-3 rounded-md border border-border bg-card p-3 text-sm">
          <p className="font-semibold">{message.text}</p>
          {message.failures.length > 0 ? (
            <ul className="mt-1 list-disc pl-5 text-muted-foreground">
              {message.failures.map((f) => <li key={f.id}>{rows.find((r) => r.id === f.id)?.receivableNumber ?? f.id}: {f.message ?? f.status}</li>)}
            </ul>
          ) : null}
        </div>
      ) : null}
      {body}
    </>
  )
}

function OperationsTable({ rows, selected, onSelect, onDecided }: {
  rows: PartnerPendingOperationRow[]
  selected: string[]
  onSelect: (ids: string[]) => void
  onDecided: (message: { text: string; failures: PartnerPendingBatchItem[] }) => void
}) {
  const pending = selectable(rows)
  const toggle = (id: string) => onSelect(selected.includes(id) ? selected.filter((x) => x !== id) : [...selected, id])
  return (
    <div className="overflow-x-auto rounded-md border border-border bg-card">
      <table className="w-full text-sm" aria-label="Baixas de aplicativos">
        <thead className="border-b border-border text-xs text-muted-foreground">
          <tr>
            <th className="px-3 py-2 text-left">
              {pending.length > 0 ? (
                <input type="checkbox" aria-label="Selecionar todas as que aguardam" className="size-5" checked={pending.every((id) => selected.includes(id))}
                  onChange={(e) => onSelect(e.target.checked ? pending : [])} />
              ) : null}
            </th>
            <th className="px-3 py-2 text-left">Pedido em</th>
            <th className="px-3 py-2 text-left">Aplicativo</th>
            <th className="px-3 py-2 text-left">Título</th>
            <th className="px-3 py-2 text-left">Operação</th>
            <th className="px-3 py-2 text-right">Valor</th>
            <th className="px-3 py-2 text-left">Motivo</th>
            <th className="px-3 py-2 text-left">Situação</th>
            <th className="px-3 py-2 text-left">Ação</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-border">
          {rows.map((r) => {
            const remaining = remainingText(r, formatMoney)
            const waiting = r.status === 'pending_approval'
            return (
              <tr key={r.id} className={waiting ? 'border-l-4 border-l-warn' : ''}>
                <td className="px-3 py-2">
                  {waiting ? <input type="checkbox" aria-label={`Selecionar ${r.receivableNumber}`} className="size-5" checked={selected.includes(r.id)} onChange={() => toggle(r.id)} /> : null}
                </td>
                <td className="px-3 py-2 tabular-nums">{formatDateTime(r.requestedAt)}</td>
                <td className="px-3 py-2">{r.appName}</td>
                <td className="px-3 py-2">
                  <Link to="/app/financeiro/receber/$id" params={{ id: r.receivableId }} className="font-semibold text-primary hover:underline">{r.receivableNumber}</Link>
                  <div className="font-mono text-xs text-muted-foreground">{r.externalId}</div>
                </td>
                <td className="px-3 py-2">{r.kindLabel}</td>
                <td className="px-3 py-2 text-right"><Money value={r.amount} /></td>
                <td className="px-3 py-2">
                  {r.reasonText}
                  {waiting && remaining ? <div className="text-xs tabular-nums text-muted-foreground">{remaining}</div> : null}
                </td>
                <td className="px-3 py-2">
                  <StatusChip tone={statusTone(r.status)}>{r.statusLabel}</StatusChip>
                  {r.decisionText ? <div className="text-xs text-muted-foreground">{r.decisionText}</div> : null}
                  {!r.decisionText && r.decidedByName ? <div className="text-xs text-muted-foreground">{r.decidedByName}{r.decidedAt ? ` em ${formatDateTime(r.decidedAt)}` : ''}</div> : null}
                  {r.note ? <div className="text-xs text-muted-foreground">{r.note}</div> : null}
                </td>
                <td className="px-3 py-2">
                  {waiting ? (
                    <div className="flex flex-wrap gap-2">
                      <ApproveOne row={r} onDone={onDecided} />
                      <RejectOne row={r} onDone={onDecided} />
                    </div>
                  ) : null}
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}

function ApproveOne({ row, onDone }: { row: PartnerPendingOperationRow; onDone: (message: { text: string; failures: PartnerPendingBatchItem[] }) => void }) {
  const idempotency = useIdempotencyKey()
  return (
    <ConfirmDialog
      verb="Aprovar"
      done="Aprovada"
      size="lg"
      title={`Aprovar a ${row.kindLabel.toLowerCase()} do ${row.appName}?`}
      description={`O ERP executa a operação como o aplicativo pediu no título ${row.receivableNumber}. Se o título mudou desde o pedido, a operação fica como não executada e o aplicativo é avisado.`}
      impact={<p className="text-sm tabular-nums">Valor: {formatMoney(row.amount)}</p>}
      trigger={<button type="button" className={secondary}>Aprovar</button>}
      onConfirm={async () => {
        const result = await approvePartnerPendingOperation(row.id, idempotency.options)
        idempotency.renew()
        onDone(batchSummary([result]))
      }}
    />
  )
}

function RejectOne({ row, onDone }: { row: PartnerPendingOperationRow; onDone: (message: { text: string; failures: PartnerPendingBatchItem[] }) => void }) {
  const idempotency = useIdempotencyKey()
  const [code, setCode] = useState('')
  const [note, setNote] = useState('')
  const invalid = rejectError(code, note)
  return (
    <ConfirmDialog
      verb="Recusar"
      done="Recusada"
      destructive
      title={`Recusar a ${row.kindLabel.toLowerCase()} do ${row.appName}?`}
      description={`O título ${row.receivableNumber} continua como está e o aplicativo recebe só o motivo escolhido. O texto interno fica no ERP.`}
      trigger={<button type="button" className={secondary}>Recusar</button>}
      onOpen={() => { setCode(''); setNote('') }}
      preconditions={[{ ok: invalid === null, text: invalid ?? '' }]}
      onConfirm={async () => {
        await rejectPartnerPendingOperation(row.id, { code, note: note.trim() }, idempotency.options)
        idempotency.renew()
        onDone({ text: 'Operação recusada. O aplicativo foi avisado.', failures: [] })
      }}
    >
      <div className="space-y-3">
        <label className="flex flex-col gap-1 text-sm font-medium">
          Motivo que vai ao aplicativo
          <select value={code} onChange={(e) => setCode(e.target.value)} className="min-h-11 rounded-md border border-input bg-background px-2 py-1.5">
            <option value="">Escolha</option>
            {REJECT_CODES.map((c) => <option key={c.code} value={c.code}>{c.label}</option>)}
          </select>
        </label>
        <label className="flex flex-col gap-1 text-sm font-medium">
          Motivo interno
          <textarea value={note} onChange={(e) => setNote(e.target.value)} maxLength={MAX_NOTE} rows={3}
            className="rounded-md border border-input bg-background px-2 py-2 text-sm" />
        </label>
      </div>
    </ConfirmDialog>
  )
}

function BatchApprove({ ids, total, onDone }: { ids: string[]; total: number; onDone: (message: { text: string; failures: PartnerPendingBatchItem[] }) => void }) {
  const idempotency = useIdempotencyKey()
  return (
    <ConfirmDialog
      verb="Aprovar"
      done="Aprovadas"
      size="lg"
      title={ids.length === 1 ? 'Aprovar 1 operação?' : `Aprovar ${ids.length} operações?`}
      description="Cada operação é executada como o aplicativo pediu. A que não puder ser executada (o título mudou, por exemplo) fica como não executada e não barra as outras."
      impact={<p className="text-sm tabular-nums">Total: {formatMoney(total)}</p>}
      trigger={<button type="button" className={primary}>{ids.length === 1 ? 'Aprovar 1 selecionada' : `Aprovar ${ids.length} selecionadas`}</button>}
      onConfirm={async () => {
        const result = await approvePartnerPendingOperationsBatch({ ids }, idempotency.options)
        idempotency.renew()
        onDone(batchSummary(result))
      }}
    />
  )
}
