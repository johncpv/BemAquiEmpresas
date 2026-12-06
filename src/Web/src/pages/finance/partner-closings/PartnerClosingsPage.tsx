import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useListPartnerClosings } from '@/api/generated/bemaqui'
import type { PartnerClosingRefusalView, PartnerClosingSummary } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { AutoAcceptToggle, OpeningAction } from './ClosingSettings'
import { competenceLabel, DICAS, reasonLabel, statusOf } from './partner-closings'

/**
 * Financeiro → Fechamentos do aplicativo (INT-09a CA 7): por competência, a situação, os totais por tipo e o resultado de cada fechamento enviado pelos aplicativos
 * parceiros, e as tentativas recusadas na chegada com o motivo por contrato (finance.view). INT-09b: o aceite automático (só o Proprietário, com o código) e
 * "Informar saldo de abertura" na recusa por advances_opening_missing; aceitar e recusar ficam no detalhe.
 */
export function PartnerClosingsPage() {
  const [clientId, setClientId] = useState('')
  const query = useListPartnerClosings(clientId ? { clientId } : undefined)

  let body
  if (query.isPending) body = <Skeleton className="h-48" />
  else if (query.isError) body = <ErrorState message="Confira a conexão e tente de novo. Se continuar, o Financeiro pode estar fora do ar." onRetry={() => query.refetch()} />
  else if (query.data.closings.length === 0 && query.data.refusals.length === 0) {
    body = (
      <EmptyState title={clientId ? 'Nenhum fechamento deste aplicativo.' : 'Nenhum fechamento recebido.'}
        description="O aplicativo parceiro envia o resultado de cada mês encerrado. Antes disso, complete o mapa de contas do aplicativo para o caminho Fechamento."
        action={<Link to="/app/configuracoes/integracoes/aplicativos" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Abrir os aplicativos</Link>} />
    )
  } else {
    body = (
      <>
        {query.data.closings.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum fechamento válido ainda.</p> : <ClosingsTable rows={query.data.closings} />}
        {query.data.refusals.length === 0 ? null : <Refusals rows={query.data.refusals} />}
      </>
    )
  }

  const apps = query.data?.apps ?? []
  return (
    <>
      <PageHeading title="Financeiro: Fechamentos do aplicativo" description="O resultado do mês por contrato, enviado pelo aplicativo parceiro e conferido na chegada." />
      {apps.length > 1 || clientId ? (
        <div className="mb-3 flex flex-wrap items-end gap-3 text-sm">
          <label className="flex flex-col gap-1">
            <span className="text-xs text-muted-foreground">Aplicativo</span>
            <select value={clientId} onChange={(e) => setClientId(e.target.value)} className="rounded-md border border-input bg-background px-2 py-1.5">
              <option value="">Todos</option>
              {apps.map((a) => <option key={a.clientId} value={a.clientId}>{a.name}</option>)}
            </select>
          </label>
        </div>
      ) : null}
      {query.data ? <AutoAcceptToggle enabled={query.data.autoAccept ?? false} /> : null}
      {body}
    </>
  )
}

function ClosingsTable({ rows }: { rows: PartnerClosingSummary[] }) {
  const open = (r: PartnerClosingSummary) => (
    <Link to="/app/financeiro/fechamentos/$id" params={{ id: r.id }} className="font-semibold text-primary hover:underline">{competenceLabel(r.competence)}</Link>
  )
  return (
    <>
      <div className="hidden overflow-x-auto rounded-md border border-border bg-card md:block">
        <table className="w-full text-sm" aria-label="Fechamentos do aplicativo">
          <thead className="border-b border-border text-xs text-muted-foreground">
            <tr>
              <th className="px-3 py-2 text-left">Competência <Dica nome="Competência" texto={DICAS.competencia} /></th>
              <th className="px-3 py-2 text-left">Aplicativo</th>
              <th className="px-3 py-2 text-left">Situação</th>
              <th className="px-3 py-2 text-right">Receita</th>
              <th className="px-3 py-2 text-right">Deduções</th>
              <th className="px-3 py-2 text-right">Repasses</th>
              <th className="px-3 py-2 text-right">Taxas</th>
              <th className="px-3 py-2 text-right">Ajustes</th>
              <th className="px-3 py-2 text-right">Resultado</th>
              <th className="px-3 py-2 text-right">Contratos</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.id} className="border-b border-border align-top last:border-0">
                <td className="px-3 py-2 tabular-nums">{open(r)}</td>
                <td className="px-3 py-2">{r.appName}<p className="text-xs text-muted-foreground">Recebido em {formatDateTime(r.receivedAt)}</p></td>
                <td className="px-3 py-2">
                  <StatusChip tone={statusOf(r.status).tone}>{statusOf(r.status).label}</StatusChip>
                  {r.autoAccepted ? <p className="mt-1 text-xs text-muted-foreground">Aceito automaticamente</p> : null}
                  {r.warningCount > 0 ? <p className="mt-1 text-xs text-warn-ink">{r.warningCount === 1 ? '1 aviso' : `${r.warningCount} avisos`}</p> : null}
                </td>
                <td className="px-3 py-2 text-right"><Money value={r.revenue} /></td>
                <td className="px-3 py-2 text-right"><Money value={r.taxDeductions} /></td>
                <td className="px-3 py-2 text-right"><Money value={r.passThroughCosts} /></td>
                <td className="px-3 py-2 text-right"><Money value={r.fees} /></td>
                <td className="px-3 py-2 text-right"><Money value={r.adjustments} highlightNegative /></td>
                <td className="px-3 py-2 text-right font-semibold"><Money value={r.result} highlightNegative /></td>
                <td className="px-3 py-2 text-right tabular-nums">{r.contractCount}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <ul className="space-y-2 md:hidden" aria-label="Fechamentos do aplicativo">
        {rows.map((r) => (
          <li key={r.id} className="rounded-md border border-border bg-card p-3 text-sm">
            <div className="flex items-start justify-between gap-2">
              <div>
                <p className="tabular-nums">{open(r)}</p>
                <p className="text-xs text-muted-foreground">{r.appName} · {r.contractCount} contrato(s)</p>
              </div>
              <StatusChip tone={statusOf(r.status).tone}>{statusOf(r.status).label}</StatusChip>
            </div>
            <div className="mt-2 flex items-center justify-between gap-2"><span>Resultado</span><Money value={r.result} highlightNegative /></div>
          </li>
        ))}
      </ul>
    </>
  )
}

function Refusals({ rows }: { rows: PartnerClosingRefusalView[] }) {
  return (
    <section aria-label="Recusados na chegada" className="mt-6">
      <h2 className="mb-2 text-base font-semibold">Recusados na chegada <Dica nome="Recusados na chegada" texto={DICAS.recusado} /></h2>
      <ul className="space-y-2">
        {rows.map((r) => (
          <li key={r.id} className="rounded-md border border-border border-l-4 border-l-crit bg-card p-3 text-sm">
            <p className="font-semibold tabular-nums">{competenceLabel(r.competence)} · {r.appName}</p>
            <p className="text-xs text-muted-foreground">Recebido em {formatDateTime(r.receivedAt)} · {r.externalId} · {r.lineCount} linha(s)</p>
            <ul className="mt-2 space-y-1">
              {r.reasons.map((group) => (
                <li key={group.contractExternalId ?? 'geral'}>
                  <span className="font-medium">{group.contractExternalId ? `Contrato ${group.contractExternalId}` : 'Geral'}:</span>{' '}
                  {group.reasons.map((reason) => reasonLabel(reason.code)).join(' · ')}
                </li>
              ))}
            </ul>
            <OpeningAction refusal={r} />
          </li>
        ))}
      </ul>
    </section>
  )
}
