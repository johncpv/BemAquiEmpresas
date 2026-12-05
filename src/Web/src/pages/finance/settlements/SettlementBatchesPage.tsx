import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useGetSettlementBatch, useListBankAccounts, useListSettlementBatches } from '@/api/generated/bemaqui'
import type { SettlementBatchRow } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { countLabel, DICAS, reconciliationSearch, replacedLabel, statusOf } from './settlement-batches'

/**
 * Financeiro → Liquidações do aplicativo (INT-14a CA 8): os lotes diários que os aplicativos parceiros mandam, por conta e data, com a situação pela conciliação,
 * o aviso de substituição e as linhas sob demanda. Só leitura (finance.view): a correção é o reenvio do lote pelo aplicativo.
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
        </div>
        <div className="flex flex-col items-end gap-1">
          <span className="flex items-center gap-1"><StatusChip tone={status.tone}>{status.label}</StatusChip><Dica nome="Situação" texto={DICAS.situacao} /></span>
          <span className="tabular-nums text-xs text-muted-foreground">Entradas <Money value={row.totalIn} /> · Saídas <Money value={row.totalOut} /> · Líquido <Money value={row.net} /></span>
        </div>
      </div>
      <div className="mt-2 flex flex-wrap gap-2">
        <button type="button" aria-expanded={open} onClick={onToggle} className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">{open ? 'Esconder linhas' : 'Ver linhas'}</button>
        <Link to={'/app/financeiro/conciliacao' as never} search={reconciliationSearch(row.bankAccountId, row.date) as never} className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">Ir para a conciliação</Link>
      </div>
      {open ? <BatchLines id={row.id} /> : null}
    </li>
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
                {l.reconciled ? <StatusChip tone="ok">Conciliada</StatusChip> : <StatusChip tone="neutral">Pendente</StatusChip>}
                {l.changed ? <span className="ml-1 inline-flex items-center gap-1"><StatusChip tone="warn">Mudou</StatusChip><Dica nome="Mudou" texto={DICAS.mudou} /></span> : null}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
