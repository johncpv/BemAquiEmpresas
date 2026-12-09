import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { useGetDashboardBalances, useGetDashboardCashForecast, useGetDashboardDecisions, useGetDashboardOverdue, useGetDashboardRevenue } from '@/api/generated/bemaqui'
import { ToggleGroup } from '@/components/form/choice'
import { Chart, type ChartSeries } from '@/components/ui/chart'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { formatDate, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { pctLabel } from '@/pages/quotes/funnel/funnel'
import { cashFlowHref, cashPoints, HOW, linkParts, meterWidth, MOBILE_ORDER, monthOf, plural, REVENUE_ORIGIN, type Scenario, SCENARIOS, scenarioOf, scenarioParam, workingDaysLabel } from './dashboard'
import { useGo } from './use-go'

/** Moldura dos blocos do painel no desenho "Sala de comando": borda fina, canto de 16 px, sem sombra. */
export const BOX = 'rounded-[16px] border border-border bg-card'

/**
 * Indicador da faixa do topo: rótulo, número grande (botão até a origem, padrão 2), linha de contexto e o que o card tiver a mais
 * (meta, aviso, detalhe). Cada um é uma região com o nome do card, com os seus estados de carregando, erro e vazio.
 */
function Tile({ code, title, label, to, value, context, alert, spark, how, query, empty, children }: {
  code: string
  title: string
  label: string
  to: string
  value: ReactNode
  context: ReactNode
  alert?: boolean
  spark?: ReactNode
  how: string
  query: { isPending: boolean; isError: boolean; refetch: () => unknown }
  empty?: { title: string; action?: ReactNode } | null
  children?: ReactNode
}) {
  const go = useGo()
  return (
    <section data-card={code === 'lowest-cash' ? undefined : code} aria-label={title} className={cn(BOX, 'min-w-0 px-4 py-3.5 lg:order-none', MOBILE_ORDER[code] ?? 'order-2')}>
      <span className="flex items-center text-xs text-muted-foreground">{label}<Dica nome={`Como calculamos: ${title}`} texto={how} /></span>
      {query.isPending ? <Skeleton className="mt-2 h-8 w-32" /> : query.isError ? (
        <p role="alert" className="mt-2 text-sm text-muted-foreground">Não foi possível carregar. <button type="button" onClick={() => void query.refetch()} className="font-semibold text-primary">Tentar de novo</button></p>
      ) : empty ? (
        <div role="status" className="mt-2 space-y-2 text-sm"><p className="font-semibold">{empty.title}</p>{empty.action}</div>
      ) : (
        <>
          <button type="button" onClick={() => go(to)} className={cn('mt-1 block max-w-full rounded-[6px] text-left font-display text-[26px] font-bold leading-tight tabular-nums hover:underline focus-visible:outline-2 focus-visible:outline-ring', alert && 'text-primary')}>
            {value}<span className="sr-only"> ({title}: ver origem)</span>
          </button>
          <span className="mt-1.5 flex items-center justify-between gap-2 text-xs text-muted-foreground"><span className="min-w-0">{context}</span>{spark}</span>
          {children}
        </>
      )}
    </section>
  )
}

/** Linha miúda de tendência ao lado do contexto (só desenho; o número está no bloco e o gráfico completo logo abaixo). */
function Spark({ values }: { values: number[] }) {
  if (values.length < 2) return null
  const min = Math.min(...values), max = Math.max(...values), span = max - min || 1
  const points = values.map((v, i) => `${(i / (values.length - 1)) * 68 + 1},${20 - ((v - min) / span) * 18}`).join(' ')
  return <svg aria-hidden="true" viewBox="0 0 70 22" className="h-[22px] w-[70px] flex-none"><polyline points={points} fill="none" stroke="var(--glow)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" /></svg>
}

const tileAction = 'inline-flex min-h-[32px] items-center rounded-[8px] border border-primary px-2.5 text-xs font-semibold text-primary hover:bg-primary-soft'
const BUCKETS = ['0–30 dias', '31–60 dias', '61–90 dias', 'Mais de 90 dias']

/** Saldo em contas (FIN-05): consolidado e por conta; o número leva a Contas e caixas. */
function BalancesTile() {
  const q = useGetDashboardBalances()
  const d = q.data
  return (
    <Tile code="balances" title="Saldo em contas" label="Em conta hoje" how={HOW.balances} to="/app/financeiro/contas" query={q}
      value={<Money value={d?.consolidated ?? 0} cents={false} highlightNegative />}
      empty={d && d.accounts.length === 0 ? { title: 'Sem contas ainda.', action: <Link to={'/app/financeiro/implantacao' as never} className={tileAction}>Implantação financeira</Link> } : null}
      context={d?.accounts.map((a) => `${a.name} ${formatMoney(a.balance, false)}`).join(', ')}>
      {d?.openingMissing ? <p className="mt-1 text-xs text-warn-ink">Há conta sem saldo inicial: o saldo pode estar incompleto.</p> : null}
    </Tile>
  )
}

/** Faturado no mês × meta (FIN-08 e CA 9): medidor, chip "Provisório" e "Definir meta" para quem pode editar. */
function RevenueTile() {
  const q = useGetDashboardRevenue()
  const d = q.data
  const title = d ? `Faturado em ${monthOf(d.month)}` : 'Faturado no mês'
  const target = d?.monthTarget
  const pct = d?.monthPct
  return (
    <Tile code="revenue" title={title} label={title} how={HOW.revenue} to={REVENUE_ORIGIN} query={q}
      value={<><Money value={d?.monthAmount ?? 0} cents={false} />{typeof target === 'number' ? <small className="ml-1 text-sm font-medium text-muted-foreground">/ {formatMoney(target, false)}</small> : null}</>}
      context={typeof target === 'number'
        ? <>{pctLabel(pct)} da meta, {d ? workingDaysLabel(d.workingDaysLeft) : null}. No ano: {formatMoney(d?.yearAmount ?? 0, false)}{typeof d?.yearTarget === 'number' ? ` de ${formatMoney(d.yearTarget, false)}` : ''}.</>
        : <>Sem meta para o mês. No ano: {formatMoney(d?.yearAmount ?? 0, false)}.</>}>
      {typeof pct === 'number' ? (
        <span role="meter" aria-label={`${pctLabel(pct)} da meta`} aria-valuemin={0} aria-valuemax={100} aria-valuenow={meterWidth(pct)} className="mt-2 block h-1.5 overflow-hidden rounded-full bg-muted">
          <span className={cn('block h-full rounded-full', pct >= 100 ? 'bg-ok' : 'bg-info')} style={{ width: `${meterWidth(pct)}%` }} />
        </span>
      ) : null}
      {d?.provisional ? <span className="mt-1.5 inline-flex items-center"><StatusChip tone="info">Provisório</StatusChip><Dica nome="Provisório" texto={HOW.provisional} /></span> : null}
      {typeof target !== 'number' && d?.canEditTargets ? <p className="mt-1.5 text-sm"><Link to={'/app/configuracoes/parametros' as never} hash="metas-de-faturamento" className="font-semibold text-primary hover:underline">Definir meta</Link></p> : null}
    </Tile>
  )
}

/** A receber vencido (FIN-06a): total, maior atraso e, no detalhe, as faixas e os 5 maiores clientes; leva à Inadimplência. */
function OverdueTile() {
  const q = useGetDashboardOverdue()
  const d = q.data
  return (
    <Tile code="overdue" title="A receber vencido" label="A receber vencido" how={HOW.overdue} to="/app/financeiro/inadimplencia" query={q} alert={(d?.total ?? 0) > 0}
      value={<Money value={d?.total ?? 0} cents={false} />}
      empty={d && d.count === 0 ? { title: 'Nenhum título vencido. Bom sinal.', action: <Link to={'/app/financeiro/receber' as never} className={tileAction}>Ver a receber</Link> } : null}
      context={d ? `${plural(d.customers, 'cliente', 'clientes')}, maior atraso ${plural(d.maxDaysLate, 'dia', 'dias')}` : null}>
      {d ? (
        <details className="mt-1 text-sm">
          <summary className="inline-flex min-h-[44px] cursor-pointer items-center text-xs font-semibold text-primary sm:min-h-0">Faixas e {plural(d.topCustomers.length, 'maior cliente', 'maiores clientes')}</summary>
          <ul aria-label="Faixas de atraso" className="mt-1.5 grid grid-cols-2 gap-1.5 text-xs">
            {d.buckets.map((b, i) => (
              <li key={b.label} className="rounded-[8px] bg-muted px-2 py-1"><span className="block text-muted-foreground">{BUCKETS[i] ?? b.label}</span><Money value={b.total} cents={false} className="font-semibold" /></li>
            ))}
          </ul>
          <ol className="mt-2 space-y-1">
            {d.topCustomers.map((c) => (
              <li key={c.partyId} className="flex justify-between gap-2">
                <Link to={`/app/financeiro/receber?situacao=vencido&cliente=${c.partyId}` as never} className="truncate text-primary hover:underline">{c.partyName || 'Cliente'}</Link>
                <Money value={c.total} cents={false} />
              </li>
            ))}
          </ol>
        </details>
      ) : null}
    </Tile>
  )
}

/** Menor saldo previsto no cenário ajustado (FIN-07), com a linha miúda das 12 semanas; leva ao fluxo de caixa ajustado. */
function LowestCashTile() {
  const q = useGetDashboardCashForecast()
  const low = q.data?.lowestAdjusted
  return <Tile code="lowest-cash" title="Menor caixa previsto" label="Menor caixa previsto" how={HOW.cash} to={cashFlowHref('adjusted')} query={q} alert={(low?.balance ?? 0) < 0} value={low ? formatMoney(low.balance, false) : '—'}
    context={low ? `em ${formatDate(low.date)}, com atrasos` : 'Sem projeção ainda'} spark={<Spark values={(q.data?.weeks ?? []).map((w) => w.adjustedBalance)} />} />
}

/** Faixa de indicadores do topo: só os que a pessoa pode ver (os mesmos códigos de card do painel). */
export function KpiStrip({ cards }: { cards: readonly string[] }) {
  const tiles = [
    cards.includes('balances') ? <BalancesTile key="b" /> : null,
    cards.includes('revenue') ? <RevenueTile key="r" /> : null,
    cards.includes('overdue') ? <OverdueTile key="o" /> : null,
    cards.includes('cash-forecast') ? <LowestCashTile key="c" /> : null,
  ].filter(Boolean)
  if (tiles.length === 0) return null
  return <div className="contents lg:grid lg:grid-cols-2 lg:gap-3 xl:grid-cols-4">{tiles}</div>
}

function BoxHeader({ title, subtitle, how, children }: { title: string; subtitle?: ReactNode; how?: string; children?: ReactNode }) {
  return (
    <header className="mb-3 flex flex-wrap items-start justify-between gap-2">
      <div className="min-w-0">
        <h2 className="inline-flex items-center font-display text-base font-semibold">{title}{how ? <Dica nome={`Como calculamos: ${title}`} texto={how} /> : null}</h2>
        {subtitle ? <p className="text-xs text-muted-foreground">{subtitle}</p> : null}
      </div>
      {children}
    </header>
  )
}

const clock = new Intl.DateTimeFormat('pt-BR', { timeZone: 'America/Sao_Paulo', hour: '2-digit', minute: '2-digit' })

/** Caixa projetado das próximas 12 semanas (FIN-07): o cenário fica na URL; "Ver origem" leva ao fluxo de caixa no mesmo cenário. */
export function CashBox({ className }: { className?: string }) {
  const q = useGetDashboardCashForecast()
  const search = useSearch({ strict: false }) as { cenario?: string }
  const navigate = useNavigate()
  const go = useGo()
  const scenario = scenarioOf(search.cenario)
  const choose = (value: Scenario) => void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, cenario: scenarioParam(value) }), replace: true } as never)
  const series: ChartSeries[] = [
    ...(scenario !== 'adjusted' ? [{ key: 'base', label: 'Base', kind: 'base' as const }] : []),
    ...(scenario !== 'base' ? [{ key: 'ajustado', label: 'Ajustado', kind: 'adjusted' as const }] : []),
  ]
  const card = q.data
  const negative = card?.firstAdjustedNegative
  return (
    <section data-card="cash-forecast" aria-label="Caixa projetado, próximas 12 semanas" className={cn(BOX, 'p-4', className)}>
      <BoxHeader title="Caixa projetado" subtitle="Próximas 12 semanas, saldo no fim de cada uma" how={HOW.cash}>
        <div className="flex flex-wrap items-center justify-end gap-x-3 gap-y-2 text-xs text-muted-foreground">
          {card ? <span className="tabular-nums">Atualizado às {clock.format(new Date(card.updatedAt))}</span> : null}
          {card ? <button type="button" onClick={() => go(cashFlowHref(scenario))} className="min-h-[44px] font-semibold text-primary sm:min-h-0">Ver origem</button> : null}
          <ToggleGroup label="Cenário" options={SCENARIOS} value={scenario} onChange={choose} />
        </div>
      </BoxHeader>
      {q.isPending ? <Skeleton className="h-64" /> : q.isError || !card ? <ErrorState title="Não foi possível carregar o caixa projetado." onRetry={() => void q.refetch()} className="py-6" /> : card.weeks.length === 0 ? (
        <EmptyState title="Sem projeção para as próximas semanas." description="Lance os títulos a receber e a pagar para ver o caixa." className="py-6"
          action={<Link to={'/app/financeiro/fluxo-de-caixa' as never} className={tileAction}>Abrir o fluxo de caixa</Link>} />
      ) : (
        <>
          <Chart title="Saldo projetado no fim de cada semana" data={cashPoints(card.weeks, scenario)} xKey="semana" xLabel="Semana até" series={series} bare
            format={(v) => formatMoney(v, false)} yReferences={[{ y: 0, label: 'Saldo zero' }]} height={250}
            summary={negative
              ? <>No cenário ajustado, o caixa fica <b className="text-crit-ink">negativo em {formatDate(negative.date)}</b> ({formatMoney(negative.balance, false)}). Hoje: {formatMoney(card.currentBalance ?? 0, false)}.</>
              : <>O caixa fica positivo nas próximas 12 semanas no cenário ajustado. Hoje: {formatMoney(card.currentBalance ?? 0, false)}.</>} />
          <details className="mt-2 text-sm">
            <summary className="inline-flex min-h-[44px] cursor-pointer items-center text-xs font-semibold text-primary sm:min-h-0">Menores saldos e saldo em 30, 60 e 90 dias</summary>
            <dl className="mt-2 grid gap-2 sm:grid-cols-3">
              {card.lowestAdjusted ? <div className="rounded-[8px] bg-muted p-2"><dt className="text-xs text-muted-foreground">Menor saldo previsto (ajustado)</dt><dd className="font-semibold tabular-nums"><span className={card.lowestAdjusted.balance < 0 ? 'text-crit-ink' : 'text-warn-ink'}>{formatMoney(card.lowestAdjusted.balance, false)}</span> em {formatDate(card.lowestAdjusted.date)}</dd></div> : null}
              {card.lowestBase ? <div className="rounded-[8px] bg-muted p-2"><dt className="text-xs text-muted-foreground">Menor saldo previsto (base)</dt><dd className="font-semibold tabular-nums">{formatMoney(card.lowestBase.balance, false)} em {formatDate(card.lowestBase.date)}</dd></div> : null}
              {typeof card.difference === 'number' ? <div className="rounded-[8px] bg-muted p-2"><dt className="text-xs text-muted-foreground">Diferença causada por atrasos</dt><dd className="font-semibold tabular-nums">{formatMoney(card.difference, false)}</dd></div> : null}
            </dl>
            {card.horizons.length > 0 ? (
              <table className="mt-2 w-full text-sm">
                <caption className="sr-only">Saldo final em 30, 60 e 90 dias</caption>
                <thead><tr className="text-left text-xs text-muted-foreground"><th scope="col">Saldo final</th><th scope="col" className="text-right">Base</th><th scope="col" className="text-right">Ajustado</th></tr></thead>
                <tbody>{card.horizons.map((h) => <tr key={h.days} className="border-t border-border"><th scope="row" className="py-1 text-left font-normal">Em {h.days} dias</th><td className="text-right tabular-nums">{formatMoney(h.baseBalance, false)}</td><td className="text-right tabular-nums">{formatMoney(h.adjustedBalance, false)}</td></tr>)}</tbody>
              </table>
            ) : null}
          </details>
        </>
      )}
    </section>
  )
}

/** "Aguardando decisão": cada linha leva à tela onde a decisão é tomada (a aprovação pede a confirmação em duas etapas lá). */
export function DecisionsBox({ className }: { className?: string }) {
  const q = useGetDashboardDecisions()
  const card = q.data
  return (
    <section data-card="decisions" aria-label="Aguardando sua decisão" className={cn(BOX, 'p-4', className)}>
      <BoxHeader title="Aguardando sua decisão" how={HOW.decisions}
        subtitle={card && card.total > 0 ? `${plural(card.total, 'item', 'itens')}, ${formatMoney(card.totalAmount, false)} no total${card.firstDue ? `; o primeiro vence em ${formatDate(card.firstDue)}` : ''}` : undefined} />
      {q.isPending ? <Skeleton className="h-40" /> : q.isError || !card ? <ErrorState title="Não foi possível carregar as decisões." onRetry={() => void q.refetch()} className="py-6" /> : card.total === 0 ? (
        <EmptyState title="Nada esperando a sua decisão agora." description="Quando uma ordem de pagamento, um aditivo ou um pedido precisar de você, ele aparece aqui." className="py-6" />
      ) : (
        <ul className="divide-y divide-border border-t border-border">
          {card.items.map((item) => {
            const parts = linkParts(item.url)
            return (
              <li key={item.kind + item.url} className="flex min-h-[52px] items-center gap-3 py-2 text-sm">
                <span className="min-w-0 flex-1">
                  <b className="block truncate font-medium">{item.title}</b>
                  <span className="block truncate text-xs text-muted-foreground">{[item.detail, item.dueDate ? `vence ${formatDate(item.dueDate)}` : null].filter(Boolean).join(' · ') || ' '}</span>
                </span>
                {typeof item.amount === 'number' ? <span className="flex-none font-display font-semibold tabular-nums">{formatMoney(item.amount, false)}</span> : null}
                <Link to={parts.to as never} search={parts.search as never} aria-label={`Decidir: ${item.title}`}
                  className="inline-flex min-h-[32px] flex-none items-center rounded-[8px] border border-primary px-2.5 text-xs font-semibold text-primary hover:bg-primary-soft">Decidir</Link>
              </li>
            )
          })}
        </ul>
      )}
    </section>
  )
}
