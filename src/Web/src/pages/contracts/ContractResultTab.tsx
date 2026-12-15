import { Link } from '@tanstack/react-router'
import { useGetContractResult } from '@/api/generated/bemaqui'
import { Kpi } from '@/components/ui/kpi'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { NO_COST_BUDGET, costLabel, pct1, pp } from '@/pages/projects/margins/margins'
import { ContractClosingsSection } from './ContractClosingsSection'
import { RESULT_DICAS, marginAlert, resultRows } from './contract-result'

const link = 'inline-flex min-h-[44px] items-center text-sm font-semibold text-primary hover:underline sm:min-h-0'

/**
 * Aba "Resultado" do contrato (EXE-07): projeto e assinatura juntos. Receita contratada, faturada, recebida, a receber e vencida por origem; custo e margem
 * prevista × atual só com projects.view_cost (a API manda `cost` nulo sem ela); MRR e a linha Assinatura só com subscriptions.view. Vencido leva ao contas a receber do cliente e
 * a margem abaixo da prevista leva aos custos do projeto.
 */
export function ContractResultTab({ contractId, partyId }: { contractId: string; partyId: string }) {
  const query = useGetContractResult(contractId)
  if (query.isPending) return <Skeleton className="h-64" />
  if (query.isError) return <ErrorState title="Não foi possível calcular o resultado." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  const r = query.data
  const t = r.total
  const alert = marginAlert(r)
  const m = r.cost?.margin

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
        <Kpi label="Contratada" value={<Money value={t.contracted} cents={false} />} context={<span className="inline-flex items-center">Marcos e assinatura<Dica nome="Receita contratada" texto={RESULT_DICAS.contratada} /></span>} />
        <Kpi label="Faturada" value={<Money value={t.billed} cents={false} />} context={<span className="inline-flex items-center">{r.titles} títulos<Dica nome="Receita faturada" texto={RESULT_DICAS.faturada} /></span>} />
        <Kpi label="Recebida" value={<Money value={t.received} cents={false} />} context={<span className="inline-flex items-center">das baixas<Dica nome="Receita recebida" texto={RESULT_DICAS.recebida} /></span>} />
        <Kpi label="A receber" value={<Money value={t.receivable} cents={false} />}
          context={t.overdue > 0
            ? <Link to={'/app/financeiro/receber' as never} search={{ situacao: 'vencido', cliente: partyId } as never} className="font-semibold text-crit-ink hover:underline">Vencido <Money value={t.overdue} cents={false} />: cobrar</Link>
            : 'Nada vencido'} />
      </div>

      {r.titles === 0 ? (
        <EmptyState title="Nenhum título emitido ainda." description="A receita faturada aparece quando as parcelas forem liberadas ou a primeira mensalidade for cobrada."
          action={<Link to="." search={{ aba: 'itens' } as never} className={link}>Ver marcos</Link>} />
      ) : null}

      {r.cost && m ? (
        <section aria-labelledby="resultado-custo" className="rounded-md border border-border bg-card p-4">
          <h3 id="resultado-custo" className="mb-3 text-sm font-semibold">Custo e margem</h3>
          {!r.cost.hasProject ? <p role="note" className="mb-3 text-sm text-muted-foreground">Contrato sem projeto: não há custo direto lançado.</p> : null}
          <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Kpi label="Custo orçado" value={<Money value={r.cost.budgeted} cents={false} />} />
            <Kpi label="Custo realizado" value={<Money value={r.cost.realized} cents={false} />} context={<span>projetado <Money value={r.cost.projected} cents={false} /></span>} />
            <Kpi label="Margem prevista" value={r.cost.noCostBudget ? <StatusChip tone="warn">{NO_COST_BUDGET}</StatusChip> : pct1(m.plannedPct)}
              context={<span className="inline-flex items-center">{m.planned !== null && m.planned !== undefined ? <Money value={m.planned} cents={false} /> : '—'}<Dica nome="Margem prevista" texto={RESULT_DICAS.margemPrevista} /></span>} />
            <Kpi label="Margem atual" value={<span className={alert === 'crit' ? 'text-crit-ink' : undefined}>{pct1(m.currentPct)}</span>}
              context={<span className="inline-flex flex-wrap items-center gap-1"><Money value={m.current} cents={false} highlightNegative />{alert ? <StatusChip tone={alert}>{pp(m.deviationPp)}</StatusChip> : null}<Dica nome="Margem atual" texto={RESULT_DICAS.margemAtual} /></span>} />
          </div>
          {r.cost.lines.length > 0 ? (
            <dl className="mt-3 grid grid-cols-2 gap-2 text-sm sm:grid-cols-6">
              {r.cost.lines.map((l) => <div key={l.costType}><dt className="text-xs text-muted-foreground">{costLabel(l.costType)}</dt><dd><Money value={l.projected} cents={false} /></dd></div>)}
            </dl>
          ) : null}
          {alert && r.projectId ? <Link to={'/app/projetos/$id' as never} params={{ id: r.projectId } as never} search={{ aba: 'custos' } as never} className={link}>Ver custos do projeto</Link> : null}
        </section>
      ) : (
        <p role="note" className="text-sm text-muted-foreground">Custo e margem exigem a permissão de ver custo.</p>
      )}

      {r.mrr ? (
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
          <Kpi label="MRR do contrato" value={<Money value={r.mrr.mrr} cents={false} />} context={<span className="inline-flex items-center">neste mês<Dica nome="MRR" texto={RESULT_DICAS.mrr} /></span>} />
          <Kpi label="ARR" value={<Money value={r.mrr.arr} cents={false} />} context="MRR × 12" />
        </div>
      ) : null}

      {r.closings ? <ContractClosingsSection closings={r.closings} /> : null}

      <table className="w-full text-sm">
        <caption className="sr-only">Receita do contrato por origem</caption>
        <thead className="hidden text-left text-xs text-muted-foreground sm:table-header-group">
          <tr><th scope="col" className="py-2">Origem</th><th scope="col" className="text-right">Contratada</th><th scope="col" className="text-right">Faturada</th><th scope="col" className="text-right">Recebida</th><th scope="col" className="text-right">A receber</th><th scope="col" className="text-right">Vencida</th></tr>
        </thead>
        <tbody>
          {resultRows(r).map((row) => (
            <tr key={row.key} className={`grid grid-cols-2 gap-1 border-t border-border py-2 sm:table-row ${row.key === 'total' ? 'font-semibold' : ''}`}>
              <th scope="row" className="col-span-2 text-left sm:py-2">{row.label}</th>
              <td className="sm:text-right"><span className="text-xs text-muted-foreground sm:hidden">Contratada </span><Money value={row.revenue.contracted} /></td>
              <td className="sm:text-right"><span className="text-xs text-muted-foreground sm:hidden">Faturada </span><Money value={row.revenue.billed} /></td>
              <td className="sm:text-right"><span className="text-xs text-muted-foreground sm:hidden">Recebida </span><Money value={row.revenue.received} /></td>
              <td className="sm:text-right"><span className="text-xs text-muted-foreground sm:hidden">A receber </span><Money value={row.revenue.receivable} /></td>
              <td className="sm:text-right"><span className="text-xs text-muted-foreground sm:hidden">Vencida </span><Money value={row.revenue.overdue} className={row.revenue.overdue > 0 ? 'text-crit-ink' : undefined} /></td>
            </tr>
          ))}
        </tbody>
      </table>
      {!r.subscriptionRevenue && r.subscriptions > 0 ? (
        <p role="note" className="text-sm text-muted-foreground">Assinatura: sem acesso. O total inclui a assinatura; o detalhe exige a permissão de ver assinaturas.</p>
      ) : null}
      <p className="text-xs text-muted-foreground">Calculado em {formatDateTime(r.updatedAt)}.</p>
    </div>
  )
}
