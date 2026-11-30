import { Link } from '@tanstack/react-router'
import { Download, X } from 'lucide-react'
import { useState } from 'react'
import { getExportRecurringRevenueUrl, useGetRecurringRevenue } from '@/api/generated/bemaqui'
import type { RecurringRevenueView, RevenueRowView } from '@/api/generated/model'
import { apiDownload } from '@/api/http'
import { Chart } from '@/components/ui/chart'
import { ColumnChart } from '@/components/ui/column-chart'
import { Kpi } from '@/components/ui/kpi'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDate, formatMoney } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { competenceLabel, compositionRows, currentMonth, DICAS, FIRST_PLAN_ROUTE, monthLabel, mrrRows, pct, seriesSummary, situationOf, upcomingOf } from './recurring-revenue'

const TITLE = 'Receita recorrente'
const PAGE_SIZE = 20
const money0 = (v: number) => formatMoney(v, false)

/**
 * Comercial → Assinaturas → "Receita recorrente" (REC-01f): cartões (MRR, ARR, ativas, novas, canceladas e churn, expansão, em atraso, ticket médio),
 * série de 12 meses com a composição, "Próximas renovações e reajustes" com a ação de cada linha, MRR por plano e a tabela que fecha com os cartões.
 * Tenant sem assinatura (Konebras): o começo, com a ação "Criar o primeiro plano".
 */
export function RecurringRevenuePage() {
  const [month, setMonth] = useState('')
  const [plan, setPlan] = useState('')
  const [party, setParty] = useState<{ id: string; name: string } | null>(null)
  const [page, setPage] = useState(1)
  const mobile = useMediaQuery(MOBILE)
  const params = { month: month || undefined, plan: plan || undefined, partyId: party?.id, page, pageSize: PAGE_SIZE }
  const query = useGetRecurringRevenue(params)
  const filtered = !!(month || plan || party)

  const exportCsv = async () => {
    try {
      await apiDownload(getExportRecurringRevenueUrl({ month: params.month, plan: params.plan, partyId: params.partyId }), `receita-recorrente-${month || currentMonth()}.csv`)
      notifySuccess('CSV exportado.')
    } catch {
      notifyError('Não foi possível exportar agora. Tente de novo.', () => void exportCsv())
    }
  }

  const data = query.data
  const ready = !!data && data.hasSubscriptions
  return (
    <>
      <PageHeading title={TITLE} description="Quanto entra todo mês com as assinaturas, quem entrou, quem saiu e o que pede atenção."
        actions={ready ? (
          <button type="button" onClick={() => void exportCsv()} className="inline-flex min-h-11 items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">
            <Download aria-hidden="true" className="size-4" /> Exportar CSV
          </button>
        ) : undefined} />
      {query.isPending ? (
        <div aria-busy="true" aria-label="Carregando a receita recorrente" className="space-y-4">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-24" />)}</div>
          <Skeleton className="h-64" />
        </div>
      ) : query.isError || !data ? (
        <ErrorState title="Não foi possível montar a receita recorrente." message="Verifique a conexão e tente de novo. Se continuar, fale com o suporte." onRetry={() => void query.refetch()} />
      ) : !data.hasSubscriptions ? (
        <EmptyState title="Nenhuma assinatura ainda."
          description="A receita recorrente aparece quando o primeiro plano mensal é vendido. Crie um item de serviço, marque como plano de assinatura e venda no orçamento."
          action={(
            <div className="flex flex-wrap justify-center gap-2">
              <Link to={FIRST_PLAN_ROUTE as never} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Criar o primeiro plano</Link>
              <Link to={'/app/orcamentos' as never} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Ir para os orçamentos</Link>
            </div>
          )} />
      ) : (
        <div className="space-y-4">
          <Filters data={data} month={month} plan={plan} party={party}
            onMonth={(m) => { setMonth(m); setPage(1) }} onPlan={(p) => { setPlan(p); setPage(1) }} onClearParty={() => { setParty(null); setPage(1) }} />
          <Cards data={data} />
          <div className="grid gap-4 lg:grid-cols-2">
            <Chart title="MRR dos últimos 12 meses" data={mrrRows(data.series)} xKey="mes" xLabel="Mês" series={[{ key: 'mrr', label: 'MRR' }]} format={money0}
              summary={seriesSummary(data.series, money0)} defaultTableOpen={mobile} />
            <ColumnChart title="Composição do MRR por mês" data={compositionRows(data.series)} xKey="mes" xLabel="Mês" format={money0} defaultTableOpen={mobile}
              summary="Entradas acima do zero (novas e reativadas, expansão por reajuste ou troca) e saídas abaixo (contração, canceladas e suspensas)."
              series={[{ key: 'novo', label: 'Novo', fill: 'solid' }, { key: 'expansao', label: 'Expansão', fill: 'solid' }, { key: 'contracao', label: 'Contração', fill: 'outline' }, { key: 'perdido', label: 'Perdido (churn e suspensão)', fill: 'outline' }]} />
          </div>
          <div className="grid gap-4 lg:grid-cols-3">
            <Upcoming data={data} className="lg:col-span-2" />
            <ByPlan data={data} onPlan={(p) => { setPlan(p); setPage(1) }} />
          </div>
          <Table data={data} mobile={mobile} filtered={filtered} page={page} onPage={setPage} onParty={(id, name) => { setParty({ id, name }); setPage(1) }} />
        </div>
      )}
    </>
  )
}

function Filters({ data, month, plan, party, onMonth, onPlan, onClearParty }: {
  data: RecurringRevenueView; month: string; plan: string; party: { id: string; name: string } | null
  onMonth: (m: string) => void; onPlan: (p: string) => void; onClearParty: () => void
}) {
  return (
    <div className="flex flex-wrap items-end gap-3">
      <label className="grid gap-1 text-sm">
        <span className="font-medium">Competência</span>
        <input type="month" value={month || currentMonth()} max={currentMonth()} onChange={(e) => onMonth(e.target.value === currentMonth() ? '' : e.target.value)}
          className="min-h-11 rounded-md border border-border bg-background px-2 tabular-nums" />
      </label>
      <label className="grid gap-1 text-sm">
        <span className="font-medium">Plano</span>
        <select value={plan} onChange={(e) => onPlan(e.target.value)} className="min-h-11 rounded-md border border-border bg-background px-2">
          <option value="">Todos os planos</option>
          {data.plans.map((p) => <option key={p} value={p}>{p}</option>)}
        </select>
      </label>
      {party ? (
        <button type="button" onClick={onClearParty} className="inline-flex min-h-11 items-center gap-1.5 rounded-full border border-border bg-card px-3 text-sm">
          Cliente: <b>{party.name}</b> <X aria-hidden="true" className="size-4" /><span className="sr-only">Limpar o filtro de cliente</span>
        </button>
      ) : <p className="text-xs text-muted-foreground">Para ver um cliente, clique no nome dele na tabela.</p>}
    </div>
  )
}

function Cards({ data }: { data: RecurringRevenueView }) {
  const c = data.cards
  const competence = monthLabel(data.competence)
  return (
    <section aria-label="Indicadores" className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <Kpi label={`MRR de ${competence}`} value={<Money value={c.mrr} />}
        context={<>{c.netNewMrr >= 0 ? '+' : '−'}{formatMoney(Math.abs(c.netNewMrr))} no mês <Dica texto={DICAS.mrr} nome="MRR" /></>} />
      <Kpi label="ARR (MRR × 12)" value={<Money value={c.arr} cents={false} />} context={<Dica texto={DICAS.arr} nome="ARR" />} />
      <Kpi label="Assinaturas com receita" value={c.activeCount.toLocaleString('pt-BR')} context={<>Ticket médio <Money value={c.averageTicket} /></>} />
      <Kpi label="Novas no mês" value={c.newCount.toLocaleString('pt-BR')}
        context={<><Money value={c.newMrr} /> novos{c.reactivationMrr > 0 ? <> · <Money value={c.reactivationMrr} /> reativados</> : null}</>} />
      <Kpi label="Canceladas no mês (churn)" value={c.churnCount.toLocaleString('pt-BR')}
        context={<><Money value={c.churnMrr} /> perdidos · churn {pct(c.churnPct)} <Dica texto={DICAS.churn} nome="churn" /></>} />
      <Kpi label="Expansão e contração" value={<Money value={c.expansionMrr - c.contractionMrr} />}
        context={<>+<Money value={c.expansionMrr} /> reajustes e trocas · −<Money value={c.contractionMrr} /></>} />
      {c.overdueCount === null || c.overdueCount === undefined ? (
        <Kpi label="Em atraso" value="—" context="Os títulos são do Financeiro: sem acesso a ele, o atraso não aparece." />
      ) : (
        <Kpi label="Em atraso" value={c.overdueCount.toLocaleString('pt-BR')}
          context={<><Money value={c.overdueBalance ?? 0} /> vencidos · inadimplência {pct(c.delinquencyPct)} <Dica texto={DICAS.delinquency} nome="inadimplência" /></>} />
      )}
      <Kpi label="Suspensas e a começar" value={(c.suspendedCount + c.startingCount).toLocaleString('pt-BR')}
        context={<>{c.suspendedCount} suspensas (<Money value={c.suspendedMrr} />) · {c.startingCount} a começar (<Money value={c.startingMrr} />)</>} />
    </section>
  )
}

function Upcoming({ data, className }: { data: RecurringRevenueView; className?: string }) {
  return (
    <section aria-labelledby="proximas" className={`space-y-2 rounded-md border border-border bg-card p-3 ${className ?? ''}`}>
      <h2 id="proximas" className="text-sm font-semibold">Próximas renovações e reajustes <span className="font-normal text-muted-foreground">(60 dias)</span></h2>
      {data.upcoming.length === 0 ? (
        <p className="text-sm text-muted-foreground">Nada nos próximos 60 dias: nenhum reajuste a confirmar, fim de fidelidade, término ou atraso.</p>
      ) : (
        <ul className="divide-y divide-border">
          {data.upcoming.map((u) => {
            const kind = upcomingOf(u.kind)
            return (
              <li key={`${u.kind}-${u.subscriptionId}-${u.date}`} className="flex flex-wrap items-center gap-2 py-2 text-sm">
                <StatusChip tone={kind.tone}>{kind.label}</StatusChip>
                <span className="tabular-nums text-muted-foreground">{formatDate(u.date)}</span>
                <span className="min-w-0 flex-1"><b>{u.customerName || 'Cliente'}</b> · {u.planName}{u.amount !== null && u.amount !== undefined ? <> · <Money value={u.amount} /></> : null}
                  <span className="block text-xs text-muted-foreground">{u.detail}</span></span>
                <Link to={u.url as never} className="inline-flex min-h-11 items-center rounded-md border border-border px-3 text-xs font-semibold sm:min-h-0 sm:py-1.5">{u.actionLabel}</Link>
              </li>
            )
          })}
        </ul>
      )}
    </section>
  )
}

function ByPlan({ data, onPlan }: { data: RecurringRevenueView; onPlan: (p: string) => void }) {
  return (
    <section aria-labelledby="por-plano" className="space-y-2 rounded-md border border-border bg-card p-3">
      <h2 id="por-plano" className="text-sm font-semibold">MRR por plano</h2>
      {data.byPlan.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum plano com receita nesta competência.</p> : (
        <ul className="space-y-1 text-sm">
          {data.byPlan.map((p) => (
            <li key={p.planName} className="flex items-center gap-2">
              <button type="button" onClick={() => onPlan(p.planName)} className="min-w-0 flex-1 truncate text-left text-primary hover:underline">{p.planName}</button>
              <span className="tabular-nums text-muted-foreground">{p.activeCount}</span>
              <Money value={p.mrr} className="w-28 text-right" />
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function Table({ data, mobile, filtered, page, onPage, onParty }: {
  data: RecurringRevenueView; mobile: boolean; filtered: boolean; page: number; onPage: (p: number) => void; onParty: (id: string, name: string) => void
}) {
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))
  const customer = (r: RevenueRowView) => (
    <button type="button" onClick={() => onParty(r.partyId, r.customerName)} className="text-left font-semibold text-primary hover:underline">{r.customerName || 'Cliente'}</button>
  )
  const open = (r: RevenueRowView) => <Link to={'/app/contratos/$id' as never} params={{ id: r.contractId } as never} search={{ aba: 'assinatura' } as never} className="text-xs font-semibold text-primary hover:underline">Abrir assinatura</Link>
  if (data.rows.length === 0) {
    return <EmptyState title={filtered ? 'Nenhuma assinatura com esses filtros.' : 'Nenhuma assinatura nesta competência.'} description={filtered ? 'Mude a competência, o plano ou limpe o cliente.' : undefined} />
  }

  return (
    <section aria-labelledby="assinaturas" className="space-y-2">
      <h2 id="assinaturas" className="text-sm font-semibold">
        Assinaturas <span className="font-normal text-muted-foreground">({data.total.toLocaleString('pt-BR')} · MRR <Money value={data.totalMrr} />)</span>
      </h2>
      {mobile ? (
        <ul className="space-y-2">
          {data.rows.map((r) => {
            const s = situationOf(r.situation)
            return (
              <li key={r.subscriptionId} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
                <div className="flex items-start justify-between gap-2">{customer(r)}<StatusChip tone={s.tone}>{s.label}</StatusChip></div>
                <p>{r.planName} · <Money value={r.monthlyAmount} />/mês</p>
                <p className="text-xs text-muted-foreground">MRR <Money value={r.mrr} /> · próxima {competenceLabel(r.nextCompetence)}</p>
                {open(r)}
              </li>
            )
          })}
        </ul>
      ) : (
        <div className="overflow-x-auto rounded-md border border-border bg-card">
          <table className="w-full border-collapse text-sm">
            <caption className="sr-only">Assinaturas da competência</caption>
            <thead className="border-b border-border text-xs text-muted-foreground">
              <tr>
                <th scope="col" className="px-3 py-2 text-left">Cliente</th>
                <th scope="col" className="px-3 py-2 text-left">Plano</th>
                <th scope="col" className="px-3 py-2 text-right">Mensalidade</th>
                <th scope="col" className="px-3 py-2 text-right">MRR</th>
                <th scope="col" className="px-3 py-2 text-left">Início</th>
                <th scope="col" className="px-3 py-2 text-left">Fidelidade até</th>
                <th scope="col" className="px-3 py-2 text-left">Situação</th>
                <th scope="col" className="px-3 py-2 text-left">Próxima competência</th>
                {data.canSeeOverdue ? <th scope="col" className="px-3 py-2 text-right">Em atraso</th> : null}
                <th scope="col" className="px-3 py-2"><span className="sr-only">Ação</span></th>
              </tr>
            </thead>
            <tbody>
              {data.rows.map((r) => {
                const s = situationOf(r.situation)
                return (
                  <tr key={r.subscriptionId} className="border-b border-border last:border-0">
                    <td className="px-3 py-2">{customer(r)}</td>
                    <td className="px-3 py-2">{r.planName}</td>
                    <td className="px-3 py-2 text-right"><Money value={r.monthlyAmount} /></td>
                    <td className="px-3 py-2 text-right font-semibold"><Money value={r.mrr} /></td>
                    <td className="px-3 py-2 tabular-nums">{r.startedOn ? formatDate(r.startedOn) : '—'}</td>
                    <td className="px-3 py-2 tabular-nums">{r.fidelityEndsOn ? formatDate(r.fidelityEndsOn) : '—'}</td>
                    <td className="px-3 py-2"><StatusChip tone={s.tone}>{s.label}</StatusChip></td>
                    <td className="px-3 py-2 tabular-nums">{competenceLabel(r.nextCompetence)}</td>
                    {data.canSeeOverdue ? <td className="px-3 py-2 text-right">{r.overdueBalance ? <Money value={r.overdueBalance} className="text-crit-ink" /> : '—'}</td> : null}
                    <td className="px-3 py-2 text-right">{open(r)}</td>
                  </tr>
                )
              })}
            </tbody>
            <tfoot className="border-t border-border font-semibold">
              <tr>
                <th scope="row" colSpan={3} className="px-3 py-2 text-left">Total do filtro ({data.total.toLocaleString('pt-BR')})</th>
                <td className="px-3 py-2 text-right"><Money value={data.totalMrr} /></td>
                <td colSpan={data.canSeeOverdue ? 6 : 5} />
              </tr>
            </tfoot>
          </table>
        </div>
      )}
      {pages > 1 ? (
        <nav aria-label="Páginas" className="flex items-center justify-end gap-2 text-sm">
          <button type="button" disabled={page <= 1} onClick={() => onPage(page - 1)} className="min-h-11 rounded-md border border-border px-3 disabled:opacity-50">Anterior</button>
          <span className="tabular-nums">{page} de {pages}</span>
          <button type="button" disabled={page >= pages} onClick={() => onPage(page + 1)} className="min-h-11 rounded-md border border-border px-3 disabled:opacity-50">Próxima</button>
        </nav>
      ) : null}
    </section>
  )
}
