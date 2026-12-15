import { Link, useParams } from '@tanstack/react-router'
import { useGetPartnerClosing } from '@/api/generated/bemaqui'
import type { PartnerClosingContractDetail, PartnerClosingDetail } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { ClosingDecision } from './ClosingDecision'
import { checkOf, competenceLabel, DICAS, statusOf, typeLabel } from './partner-closings'

/**
 * Detalhe do fechamento do aplicativo (INT-09a CA 7): totais por tipo, as conferências do plano §5.3 (soma, contratos, mapa, adiantamentos, caixa × lotes e títulos),
 * os avisos ("Em trânsito: R$ X") e as linhas por contrato com a conta e o centro de custo do mapa na chegada. Aceitar e recusar (INT-09b) em {@link ClosingDecision}.
 */
export function PartnerClosingPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetPartnerClosing(id)

  let body
  if (query.isPending) body = <Skeleton className="h-64" />
  else if (query.isError) {
    body = (
      <ErrorState message="O fechamento não foi encontrado ou o Financeiro está fora do ar. Volte à lista e abra de novo." onRetry={() => query.refetch()} />
    )
  } else body = <Detail closing={query.data} onReload={() => query.refetch()} />

  return (
    <>
      <PageHeading title={query.data ? `Fechamento ${competenceLabel(query.data.summary.competence)}` : 'Fechamento do aplicativo'}
        description={query.data ? `${query.data.summary.appName} · recebido em ${formatDateTime(query.data.summary.receivedAt)}` : undefined} />
      <p className="mb-3 text-sm"><Link to="/app/financeiro/fechamentos" className="text-primary hover:underline">Voltar aos fechamentos</Link></p>
      {body}
    </>
  )
}

function Detail({ closing, onReload }: { closing: PartnerClosingDetail; onReload: () => Promise<unknown> }) {
  const s = closing.summary
  const status = statusOf(s.status)
  return (
    <div className="space-y-5">
      <section aria-label="Resumo" className="rounded-md border border-border bg-card p-4 text-sm">
        <div className="mb-3 flex flex-wrap items-center gap-2">
          <StatusChip tone={status.tone}>{status.label}</StatusChip>
          {s.status === 'AwaitingAcceptance' ? <Dica nome="Aguardando aceite" texto={DICAS.aguardando} /> : null}
          {s.autoAccepted ? <StatusChip tone="info">Aceito automaticamente</StatusChip> : null}
          <span className="text-xs text-muted-foreground">{s.externalId} · {s.lineCount} linha(s) · {s.contractCount} contrato(s)</span>
        </div>
        <dl className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
          <Total label="Receita" value={s.revenue} />
          <Total label="Deduções" value={s.taxDeductions} />
          <Total label="Repasses" value={s.passThroughCosts} />
          <Total label="Taxas" value={s.fees} />
          <Total label="Ajustes" value={s.adjustments} />
          <Total label="Resultado" value={s.result} strong />
        </dl>
      </section>

      <ClosingDecision closing={closing} onReload={onReload} />

      {closing.warnings.length === 0 ? null : (
        <section role="status" aria-label="Avisos" className="rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">
          {closing.warnings.map((w) => <p key={w.code}>{w.message}{w.code === 'cash_in_transit' ? <Dica nome="Em trânsito" texto={DICAS.emTransito} /> : null}</p>)}
        </section>
      )}

      <section aria-label="Conferências" className="rounded-md border border-border bg-card p-4 text-sm">
        <h2 className="mb-2 text-base font-semibold">Conferências</h2>
        <ul className="divide-y divide-border">
          {closing.checks.map((c) => (
            <li key={c.code} className="flex flex-wrap items-start justify-between gap-2 py-2">
              <div>
                <p className="font-medium">{c.label}</p>
                <p className="text-xs text-muted-foreground">{c.message}</p>
              </div>
              <StatusChip tone={checkOf(c.state).tone}>{checkOf(c.state).label}</StatusChip>
            </li>
          ))}
        </ul>
      </section>

      {closing.customerAdvances ? (
        <section aria-label="Adiantamentos" className="rounded-md border border-border bg-card p-4 text-sm">
          <h2 className="mb-2 text-base font-semibold">Adiantamentos de clientes</h2>
          <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Total label="Saldo inicial" value={closing.customerAdvances.opening} />
            <Total label="Recargas" value={closing.customerAdvances.topups} />
            <Total label="Consumo" value={closing.customerAdvances.consumed} />
            <Total label="Saldo final" value={closing.customerAdvances.closing} strong />
          </dl>
        </section>
      ) : null}

      <section aria-label="Linhas por contrato" className="space-y-3">
        <h2 className="text-base font-semibold">Linhas por contrato</h2>
        {closing.contracts.map((c) => <ContractCard key={c.contractExternalId} contract={c} />)}
      </section>
    </div>
  )
}

function Total({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className={strong ? 'text-base font-semibold' : undefined}><Money value={value} highlightNegative /></dd>
    </div>
  )
}

function ContractCard({ contract }: { contract: PartnerClosingContractDetail }) {
  return (
    <details className="rounded-md border border-border bg-card p-3 text-sm">
      <summary className="flex cursor-pointer flex-wrap items-center justify-between gap-2">
        <span>
          <Link to="/app/contratos/$id" params={{ id: contract.contractId }} className="font-semibold text-primary hover:underline">{contract.contractNumber}</Link>
          <span className="ml-2 text-xs text-muted-foreground">{contract.contractExternalId} · {contract.lineCount} linha(s)</span>
        </span>
        <span className="font-semibold"><Money value={contract.result} highlightNegative /></span>
      </summary>
      <div className="mt-2 overflow-x-auto">
        <table className="w-full text-sm" aria-label={`Linhas do contrato ${contract.contractNumber}`}>
          <thead className="border-b border-border text-xs text-muted-foreground">
            <tr>
              <th className="px-2 py-1 text-left">Tipo</th>
              <th className="px-2 py-1 text-left">Categoria</th>
              <th className="px-2 py-1 text-left">Conta</th>
              <th className="px-2 py-1 text-left">Centro de custo</th>
              <th className="px-2 py-1 text-left">Memo</th>
              <th className="px-2 py-1 text-right">Valor</th>
            </tr>
          </thead>
          <tbody>
            {contract.lines.map((l) => (
              <tr key={l.position} className="border-b border-border last:border-0">
                <td className="px-2 py-1">{typeLabel(l.type)}{l.adjustsCompetence ? <span className="ml-1 text-xs text-muted-foreground tabular-nums">de {competenceLabel(l.adjustsCompetence)}</span> : null}</td>
                <td className="px-2 py-1">{l.category ?? '—'}</td>
                <td className="px-2 py-1"><span className="tabular-nums">{l.accountCode}</span> {l.accountName}</td>
                <td className="px-2 py-1">{l.costCenterName ?? '—'}</td>
                <td className="px-2 py-1">{l.memo ?? '—'}</td>
                <td className="px-2 py-1 text-right"><Money value={l.amount} highlightNegative /></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  )
}
