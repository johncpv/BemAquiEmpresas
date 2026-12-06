import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  checkSettlementBatchWithoutStatement, getGetSettlementBatchQueryKey, getListSettlementBatchesQueryKey, uncheckSettlementBatchWithoutStatement, useGetSettlementBatch, useListBankAccounts,
  useListSettlementBatches,
} from '@/api/generated/bemaqui'
import type { SettlementBatchRow } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate, formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { canCheckWithoutStatement, countLabel, DICAS, reconciliationSearch, replacedLabel, STATEMENT_ARRIVED, statementArrived, statusOf } from './settlement-batches'

/**
 * Financeiro → Liquidações do aplicativo (INT-14a CA 8): os lotes diários que os aplicativos parceiros mandam, por conta e data, com a situação pela conciliação,
 * o aviso de substituição e as linhas sob demanda (finance.view): a correção é o reenvio do lote pelo aplicativo. INT-14b: "Conferido sem extrato" na conta
 * de gateway sem extrato, com finance.approve.
 */
export function SettlementBatchesPage() {
  const [account, setAccount] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<string | null>(null)
  const accounts = useListBankAccounts({ pageSize: 100 })
  const query = useListSettlementBatches({ bankAccountId: account || undefined, from: from || undefined, to: to || undefined, page })
  const filtered = Boolean(account || from || to)

  let body
  if (query.isPending) body = <Skeleton className="h-48" />
  else if (query.isError) body = <ErrorState message="Confira a conexão e tente de novo. Se continuar, o Financeiro pode estar fora do ar." onRetry={() => query.refetch()} />
  else if (query.data.items.length === 0) {
    body = filtered
      ? <EmptyState title="Nenhum lote com esses filtros." description="Limpe os filtros para ver todos." action={<button type="button" onClick={() => { setAccount(''); setFrom(''); setTo(''); setPage(1) }} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Limpar filtros</button>} />
      : (
        <EmptyState title="Nenhum lote recebido ainda."
          description="O aplicativo parceiro manda um lote por conta e dia. Antes, ligue as chaves de conta e complete o mapa de contas do aplicativo."
          action={<Link to="/app/configuracoes/integracoes/aplicativos" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Abrir os aplicativos</Link>} />
      )
  } else {
    const rows = query.data.items
    body = (
      <>
        <ul className="space-y-2" aria-label="Lotes de liquidação">
          {rows.map((r) => <BatchItem key={r.id} row={r} open={open === r.id} onToggle={() => setOpen(open === r.id ? null : r.id)} />)}
        </ul>
        {query.data.total > query.data.pageSize ? (
          <div className="mt-3 flex items-center justify-end gap-2 text-sm">
            <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)} className="rounded-md border border-border px-3 py-1.5 disabled:opacity-50">Anterior</button>
            <span className="tabular-nums">Página {page}</span>
            <button type="button" disabled={page * query.data.pageSize >= query.data.total} onClick={() => setPage(page + 1)} className="rounded-md border border-border px-3 py-1.5 disabled:opacity-50">Próxima</button>
          </div>
        ) : null}
      </>
    )
  }

  return (
    <>
      <PageHeading title="Financeiro: Liquidações do aplicativo" description="O resumo diário do que entrou e saiu pela operação dos aplicativos parceiros: uma linha do lote, um lançamento na conta." />
      <div className="mb-3 flex flex-wrap items-end gap-3 text-sm">
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">Conta</span>
          <select value={account} onChange={(e) => { setAccount(e.target.value); setPage(1) }} className="rounded-md border border-input bg-background px-2 py-1.5">
            <option value="">Todas</option>
            {(accounts.data?.items ?? []).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        </label>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">De</span>
          <input type="date" value={from} onChange={(e) => { setFrom(e.target.value); setPage(1) }} className="rounded-md border border-input bg-background px-2 py-1.5" />
        </label>
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">Até</span>
          <input type="date" value={to} onChange={(e) => { setTo(e.target.value); setPage(1) }} className="rounded-md border border-input bg-background px-2 py-1.5" />
        </label>
      </div>
      {body}
    </>
  )
}

function BatchItem({ row, open, onToggle }: { row: SettlementBatchRow; open: boolean; onToggle: () => void }) {
  const status = statusOf(row.status)
  const replaced = replacedLabel(row.replacedAt)
  return (
    <li className="rounded-md border border-border bg-card p-3 text-sm">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div>
          <p className="font-semibold tabular-nums">{formatDate(row.date)} · {row.bankAccountName}</p>
          <p className="text-xs text-muted-foreground">{row.appName} · {row.externalId} · {row.lineCount === 1 ? '1 linha' : `${row.lineCount} linhas`}</p>
          {replaced ? <p className="mt-1 text-xs text-warn-ink">{replaced}</p> : null}
          {statementArrived(row) ? <p role="status" className="mt-1 text-xs font-semibold text-warn-ink">{STATEMENT_ARRIVED}</p> : null}
          {row.checkedWithoutStatementAt ? (
            <p className="mt-1 text-xs text-muted-foreground">Conferido sem extrato em {formatDateTime(row.checkedWithoutStatementAt)}: {row.checkedWithoutStatementReason}</p>
          ) : null}
        </div>
        <div className="flex flex-col items-end gap-1">
          <span className="flex items-center gap-1"><StatusChip tone={status.tone}>{status.label}</StatusChip><Dica nome="Situação" texto={DICAS.situacao} /></span>
          <span className="tabular-nums text-xs text-muted-foreground">Entradas <Money value={row.totalIn} /> · Saídas <Money value={row.totalOut} /> · Líquido <Money value={row.net} /></span>
        </div>
      </div>
      <div className="mt-2 flex flex-wrap gap-2">
        <button type="button" aria-expanded={open} onClick={onToggle} className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">{open ? 'Esconder linhas' : 'Ver linhas'}</button>
        <Link to={'/app/financeiro/conciliacao' as never} search={reconciliationSearch(row.bankAccountId, row.date) as never} className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">Ir para a conciliação</Link>
        <CheckWithoutStatement row={row} />
      </div>
      {open ? <BatchLines id={row.id} /> : null}
    </li>
  )
}

/** INT-14b CA 6: "Conferido sem extrato" (conta de gateway sem extrato no dia), com motivo, e o desfazer; só para quem aprova em Caixa e pagamentos. */
function CheckWithoutStatement({ row }: { row: SettlementBatchRow }) {
  const canApprove = useCan('finance.approve')
  const client = useQueryClient()
  const [reason, setReason] = useState('')
  if (!canApprove) return null
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getListSettlementBatchesQueryKey() })
    await client.invalidateQueries({ queryKey: getGetSettlementBatchQueryKey(row.id) })
  }
  const button = 'rounded-md border border-border px-2.5 py-1 text-xs font-semibold'
  if (row.status === 'CheckedWithoutStatement') {
    return (
      <ConfirmDialog verb="Desfazer conferência" done="Conferência desfeita" title="Desfazer a conferência sem extrato?"
        description="O lote volta a Recebido. A auditoria guarda quem conferiu, quando e o motivo."
        onConfirm={async () => { await uncheckSettlementBatchWithoutStatement(row.id, { version: row.version }); await refresh() }}
        trigger={<button type="button" className={button}>Desfazer conferência</button>} />
    )
  }

  if (!canCheckWithoutStatement(row)) return null
  return (
    <span className="inline-flex items-center">
      <ConfirmDialog verb="Conferido sem extrato" done="Lote conferido" title={`Marcar o lote de ${formatDate(row.date)} como conferido sem extrato?`}
        description="A conta de gateway não tem extrato neste dia. Registre como você conferiu o lote (no painel do gateway, por exemplo). Nada é conciliado nem lançado."
        onOpen={() => setReason('')}
        preconditions={[{ ok: reason.trim().length > 0, text: reason.trim().length > 0 ? 'Pronto para registrar.' : 'Informe o motivo.' }]}
        onConfirm={async () => { await checkSettlementBatchWithoutStatement(row.id, { reason: reason.trim(), version: row.version }); await refresh() }}
        trigger={<button type="button" className={button}>Conferido sem extrato</button>}>
        <label className="block space-y-1 text-sm font-medium">Motivo
          <textarea value={reason} maxLength={200} rows={3} onChange={(e) => setReason(e.target.value)} className={inputClass} placeholder="Conferido no painel do gateway" />
        </label>
      </ConfirmDialog>
      <Dica nome="Conferido sem extrato" texto={DICAS.semExtrato} />
    </span>
  )
}

function BatchLines({ id }: { id: string }) {
  const detail = useGetSettlementBatch(id)
  if (detail.isPending) return <Skeleton className="mt-3 h-24" />
  if (detail.isError) return <ErrorState className="mt-3" title="Não foi possível carregar as linhas." onRetry={() => detail.refetch()} />
  return (
    <div className="mt-3 overflow-x-auto">
      <table className="w-full text-xs" aria-label="Linhas do lote">
        <thead className="border-b border-border text-muted-foreground">
          <tr>
            <th className="px-2 py-1 text-left">Tipo <Dica nome="Lançamento resumido" texto={DICAS.resumido} /></th>
            <th className="px-2 py-1 text-right">Valor</th>
            <th className="px-2 py-1 text-left">Contrato e categoria</th>
            <th className="px-2 py-1 text-left">Conta do plano</th>
            <th className="px-2 py-1 text-left">Centro de custo</th>
            <th className="px-2 py-1 text-left">Conciliação</th>
          </tr>
        </thead>
        <tbody>
          {detail.data.lines.map((l) => (
            <tr key={l.id} className="border-b border-border align-top last:border-0">
              <td className="px-2 py-1">
                <p className="font-semibold">{l.typeLabel}</p>
                <p className="text-muted-foreground">{countLabel(l.count)}{l.counterAccountName ? ` · para ${l.counterAccountName}` : ''}</p>
                {l.memo ? <p className="text-muted-foreground">{l.memo}</p> : null}
              </td>
              <td className="px-2 py-1 text-right"><Money value={l.effect} /></td>
              <td className="px-2 py-1">{[l.contractExternalId, l.category].filter(Boolean).join(' · ') || <span className="text-muted-foreground">Sem contrato</span>}</td>
              <td className="px-2 py-1">{l.accountName ?? <span className="text-muted-foreground">Fora da DRE (transferência)</span>}</td>
              <td className="px-2 py-1">{l.costCenterName ?? '—'}</td>
              <td className="px-2 py-1">
                {l.reconciled ? <StatusChip tone="ok">Conciliada</StatusChip> : l.partial
                  ? <span className="inline-flex items-center gap-1"><StatusChip tone="warn">Parcial</StatusChip><Dica nome="Parcial" texto={DICAS.parcial} /></span>
                  : <StatusChip tone="neutral">Pendente</StatusChip>}
                {l.changed ? <span className="ml-1 inline-flex items-center gap-1"><StatusChip tone="warn">Mudou</StatusChip><Dica nome="Mudou" texto={DICAS.mudou} /></span> : null}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
