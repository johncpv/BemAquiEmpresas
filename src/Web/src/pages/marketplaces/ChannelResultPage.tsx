import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { type ReactNode, useState } from 'react'
import {
  getExportChannelResultUrl, useGetChannelResult, useListChannelAccounts, useListChannelResultAccounts, useListChannelResultOrders, useListChannelResultProducts,
} from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ChannelResultAccountRow, ChannelResultDto, ChannelResultOrderRow, ChannelResultProductRow, ChannelResultTotals } from '@/api/generated/model'
import { ColumnChart } from '@/components/ui/column-chart'
import { ExportMenu } from '@/components/ui/export-menu'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDate, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { PageHeading } from '@/shell/PageHeading'
import { accountTitle } from './channels'
import { PayoutPendingNote, TaxChip } from './ChannelOrderResult'
import {
  BEFORE_TAX, confirmedPhrase, defaultMode, ESTIMATED_TAX, FINAL, FORMULA, formatPercent, MISSING_TAX, MODES, money, NO_COST, NO_COST_PERMISSION, NO_FINANCE, noCostPhrase,
  alertTarget, FEES_TO_CONFIRM, feesToConfirmPhrase, outsidePhrase, PAYOUT_PENDING, periodShortcut, PREVIEW, previousPhrase, RESULT_DICAS, RESULT_EMPTY, RESULT_ERROR, RESULT_TITLE, type ResultMode, type ResultSearch, SEE_AS_TABLE, SEE_PRODUCT, VIEWS,
} from './results'

const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const PAGE_SIZE = 25

/**
 * Canais de venda → Resultado do canal (MKT-00n CA 5 a 22): quanto sobrou por conta, por produto e por pedido, no período. Os números vêm prontos do servidor
 * (a margem é a do Vendas; aqui só se escolhe previsto, realizado ou os dois). Sem `sales.view_cost`, só pedidos, unidades e receita.
 */
export function ChannelResultPage() {
  const search = useSearch({ strict: false }) as ResultSearch
  const navigate = useNavigate()
  const mobile = useMediaQuery(MOBILE)
  const [chosenMode, setMode] = useState<ResultMode | null>(null)
  const accounts = useListChannelAccounts()
  const month = periodShortcut('month')
  const from = search.de ?? month.from
  const to = search.ate ?? month.to
  const query = useGetChannelResult({ from, to, accountId: search.conta })
  const go = (next: ResultSearch) => void navigate({ to: '.', replace: true, search: { ...search, ...next } as never })
  const view = VIEWS.some((v) => v.value === search.visao) ? (search.visao as string) : 'contas'

  const data = query.data
  const mode = chosenMode ?? defaultMode(mobile, data?.totals.allFinal ?? false)
  return (
    <>
      <PageHeading title={RESULT_TITLE}
        description={<span className="inline-flex items-center">Quanto sobrou das vendas nos canais: {FORMULA}.<Dica nome="Previsto × realizado" texto={RESULT_DICAS.previstoRealizado} /></span>}
        actions={data && data.totals.orders > 0 ? <ExportMenu url={(format) => getExportChannelResultUrl({ format, from, to, accountId: search.conta, only: view === 'pedidos' ? search.so : undefined })} fileBase="resultado-do-canal" /> : null} />
      <Filters from={from} to={to} account={search.conta} accounts={accounts.data ?? []} mode={mode}
        onPeriod={(p) => go({ de: p.from, ate: p.to, pagina: undefined })} onAccount={(id) => go({ conta: id, pagina: undefined })} onMode={setMode} />
      {query.isPending ? (
        <div className="space-y-3" aria-busy="true" aria-label="Calculando o resultado"><Skeleton className="h-24" /><Skeleton className="h-56" /><Skeleton className="h-40" /></div>
      ) : query.isError || !data ? (
        <ErrorState title={RESULT_ERROR} message="Verifique a conexão e tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
      ) : data.totals.orders === 0 ? (
        <EmptyState title={RESULT_EMPTY} action={<Link to="/app/canais/pedidos" className={secondary}>Ver os pedidos do canal</Link>} />
      ) : (
        <div className="space-y-4">
          <Notes data={data} />
          <Alerts data={data} onOpen={(view) => go({ ...alertTarget(view), pagina: undefined })} />
          <Cards totals={data.totals} previous={data.previous} canSeeCost={data.canSeeCost} mode={mode} />
          {data.canSeeCost ? <FeesComposition data={data} mode={mode} /> : null}
          <Weeks data={data} mobile={mobile} />
          <div role="tablist" aria-label="Visão" className="flex flex-wrap gap-2">
            {VIEWS.map((v) => (
              <button key={v.value} type="button" role="tab" aria-selected={view === v.value} onClick={() => go({ visao: v.value, so: undefined, pagina: undefined })}
                className={cn(secondary, view === v.value && 'border-primary text-primary')}>{v.label}</button>
            ))}
          </div>
          {search.so ? (
            <p className="flex flex-wrap items-center gap-2 text-sm">
              <StatusChip tone="info">Filtrado pelo alerta</StatusChip>
              <button type="button" className="font-semibold text-primary" onClick={() => go({ so: undefined, pagina: undefined })}>Tirar o filtro</button>
            </p>
          ) : null}
          {view === 'contas' ? <AccountsView from={from} to={to} account={search.conta} mode={mode} mobile={mobile} canSeeCost={data.canSeeCost} /> : null}
          {view === 'produtos' ? <ProductsView from={from} to={to} account={search.conta} only={search.so} page={search.pagina ?? 1} mode={mode} mobile={mobile} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} /> : null}
          {view === 'pedidos' ? <OrdersView from={from} to={to} account={search.conta} only={search.so} page={search.pagina ?? 1} mode={mode} mobile={mobile} onPage={(p) => go({ pagina: p > 1 ? p : undefined })} /> : null}
        </div>
      )}
    </>
  )
}

function Filters({ from, to, account, accounts, mode, onPeriod, onAccount, onMode }: {
  from: string; to: string; account?: string; accounts: ChannelAccountSummary[]; mode: ResultMode
  onPeriod: (p: { from: string; to: string }) => void; onAccount: (id: string | undefined) => void; onMode: (m: ResultMode) => void
}) {
  return (
    <div className="mb-4 flex flex-wrap items-end gap-3">
      <label className="flex flex-col gap-1 text-sm font-semibold">De<input type="date" value={from} max={to} onChange={(e) => e.target.value && onPeriod({ from: e.target.value, to })} className={input} /></label>
      <label className="flex flex-col gap-1 text-sm font-semibold">Até<input type="date" value={to} min={from} onChange={(e) => e.target.value && onPeriod({ from, to: e.target.value })} className={input} /></label>
      <div className="flex flex-wrap gap-2" role="group" aria-label="Atalhos do período">
        <button type="button" className={secondary} onClick={() => onPeriod(periodShortcut('month'))}>Este mês</button>
        <button type="button" className={secondary} onClick={() => onPeriod(periodShortcut('previous'))}>Mês passado</button>
        <button type="button" className={secondary} onClick={() => onPeriod(periodShortcut('last30'))}>Últimos 30 dias</button>
      </div>
      {accounts.length > 1 ? (
        <label className="flex min-w-56 flex-col gap-1 text-sm font-semibold">
          Conta
          <select value={account ?? ''} onChange={(e) => onAccount(e.target.value || undefined)} className={input}>
            <option value="">Todas as contas</option>
            {accounts.map((a) => <option key={a.id} value={a.id}>{accountTitle(a)}</option>)}
          </select>
        </label>
      ) : null}
      <fieldset className="flex flex-col gap-1 text-sm font-semibold">
        <legend className="mb-1">Tarifas</legend>
        <div className="inline-flex overflow-hidden rounded-md border border-border">
          {MODES.map((m) => (
            <button key={m.value} type="button" aria-pressed={mode === m.value} onClick={() => onMode(m.value)}
              className={cn('min-h-11 px-3 text-sm', mode === m.value ? 'bg-primary text-primary-foreground' : 'bg-card')}>{m.label}</button>
          ))}
        </div>
      </fieldset>
    </div>
  )
}

function Notes({ data }: { data: ChannelResultDto }) {
  const t = data.totals
  const confirmed = data.canSeeCost ? confirmedPhrase(t.confirmedPercent) : null
  const noCost = data.canSeeCost ? noCostPhrase(t.noCostOrders) : null
  const toConfirm = data.canSeeCost ? feesToConfirmPhrase(t.feesToConfirmOrders) : null
  return (
    <div className="space-y-1 text-sm">
      {!data.canSeeCost ? <p role="note" className="rounded-md border border-info-soft bg-info-soft px-3 py-2 text-info-ink">{NO_COST_PERMISSION}</p> : null}
      {!data.financeReleased ? <p className="text-muted-foreground">{NO_FINANCE}</p> : null}
      {confirmed ? <p className="tabular-nums">{confirmed}</p> : null}
      {noCost ? <p className="flex flex-wrap items-center gap-2"><StatusChip tone="warn">{NO_COST}</StatusChip><span className="tabular-nums">{noCost}</span><Link to="/app/canais/resultado" search={{ visao: 'pedidos', so: 'no-cost' } as never} className="font-semibold text-primary">{SEE_PRODUCT}</Link></p> : null}
      {toConfirm ? <p className="flex flex-wrap items-center gap-2"><StatusChip tone="warn">{FEES_TO_CONFIRM}</StatusChip><Dica nome={FEES_TO_CONFIRM} texto={RESULT_DICAS.tarifasAConfirmar} /><span className="tabular-nums">{toConfirm}</span></p> : null}
      {data.canSeeCost && t.payoutPendingOrders > 0 ? <PayoutPendingNote /> : null}
      {data.canSeeCost && t.missingTaxOrders > 0 ? (
        <p className="flex flex-wrap items-center gap-2"><StatusChip tone="warn">{MISSING_TAX}</StatusChip><Dica nome={MISSING_TAX} texto={RESULT_DICAS.semImposto} /><span className="tabular-nums">{t.missingTaxOrders} {t.missingTaxOrders === 1 ? 'pedido' : 'pedidos'}: a sobra deles é {BEFORE_TAX.toLowerCase()}.</span></p>
      ) : null}
      {data.canSeeCost && t.estimatedTaxOrders > 0 ? (
        <p className="flex flex-wrap items-center gap-2"><StatusChip tone="info">{ESTIMATED_TAX}</StatusChip><Dica nome={ESTIMATED_TAX} texto={RESULT_DICAS.impostoEstimado} /><span className="tabular-nums">{t.estimatedTaxOrders} {t.estimatedTaxOrders === 1 ? 'pedido' : 'pedidos'}</span></p>
      ) : null}
    </div>
  )
}

function Alerts({ data, onOpen }: { data: ChannelResultDto; onOpen: (view: string) => void }) {
  if (data.alerts.length === 0) return null
  return (
    <ul className="space-y-2" aria-label="Alertas">
      {data.alerts.slice(0, 3).map((a) => (
        <li key={a.code}>
          <button type="button" onClick={() => onOpen(a.view)} className="w-full rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-left text-sm font-semibold text-warn-ink">{a.text}</button>
        </li>
      ))}
    </ul>
  )
}

/** Valor da sobra conforme o seletor: previsto, o melhor conhecido (realizado quando houver) ou os dois. */
function leftoverText(t: Pick<ChannelResultTotals, 'leftoverExpected' | 'leftoverBest' | 'pctExpected' | 'pctBest'>, mode: ResultMode): string {
  const e = `${money(t.leftoverExpected)} (${formatPercent(t.pctExpected)})`
  const b = `${money(t.leftoverBest)} (${formatPercent(t.pctBest)})`
  if (mode === 'Expected') return e
  if (mode === 'Final') return b
  return e === b ? e : `${e} · ${b}`
}

function feesText(expected: number | null | undefined, best: number | null | undefined, mode: ResultMode): string {
  if (mode === 'Expected') return money(expected)
  if (mode === 'Final') return money(best)
  return expected === best ? money(expected) : `${money(expected)} · ${money(best)}`
}

/** "Previsto" em todo número previsto (CA 10). */
function StageChip({ mode, allFinal }: { mode: ResultMode; allFinal: boolean }) {
  if (mode === 'Expected' || !allFinal) return <StatusChip tone="info">{PREVIEW}</StatusChip>
  return <StatusChip tone="ok">{FINAL}</StatusChip>
}

function Cards({ totals: t, previous, canSeeCost, mode }: { totals: ChannelResultTotals; previous: ChannelResultTotals; canSeeCost: boolean; mode: ResultMode }) {
  const prev = previousPhrase(t.revenue, previous.revenue)
  return (
    <section aria-label="Totais do período" className="grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
      <Card label="Receita" value={formatMoney(t.revenue)} note={[`${t.orders.toLocaleString('pt-BR')} ${t.orders === 1 ? 'pedido' : 'pedidos'}`, prev, canSeeCost ? outsidePhrase(t.noCostRevenue, t.feesToConfirmRevenue) : null].filter(Boolean).join(' · ')} />
      {canSeeCost ? (
        <>
          <Card label="Custo" value={money(t.cost)} />
          <Card label="Tarifas do canal" value={feesText(t.feesExpected, t.feesBest, mode)} chip={<StageChip mode={mode} allFinal={t.allFinal} />} />
          <Card label="Imposto" value={money(t.tax)} note={t.missingTaxOrders > 0 ? `${MISSING_TAX} em ${t.missingTaxOrders}` : undefined} />
          <Card label="Sobrou" value={leftoverText(t, mode)} strong chip={<StageChip mode={mode} allFinal={t.allFinal} />}
            note={[t.missingTaxOrders > 0 ? BEFORE_TAX : null, previousPhrase(t.leftoverBest, previous.leftoverBest)].filter(Boolean).join(' · ') || undefined} />
        </>
      ) : null}
    </section>
  )
}

function Card({ label, value, note, chip, strong }: { label: string; value: string; note?: string; chip?: ReactNode; strong?: boolean }) {
  return (
    <div className="space-y-1 rounded-md border border-border bg-card p-3">
      <div className="flex items-center justify-between gap-2 text-xs text-muted-foreground"><span>{label}</span>{chip}</div>
      <div className={cn('font-display tabular-nums', strong ? 'text-xl font-bold' : 'text-lg font-semibold')}>{value}</div>
      {note ? <div className="text-xs text-muted-foreground tabular-nums">{note}</div> : null}
    </div>
  )
}

/** A composição: receita − custo − tarifas do canal por tipo − imposto = sobrou, em barra e em tabela (CA 5). */
function FeesComposition({ data, mode }: { data: ChannelResultDto; mode: ResultMode }) {
  const t = data.totals
  const outside = outsidePhrase(t.noCostRevenue, t.feesToConfirmRevenue)
  const fees = mode === 'Expected' ? t.feesExpected : t.feesBest
  const left = mode === 'Expected' ? t.leftoverExpected : t.leftoverBest
  const parts = [
    { key: 'custo', label: 'Custo', value: t.cost ?? 0, cls: 'bg-[var(--chart-2)]' },
    { key: 'tarifas', label: 'Tarifas do canal', value: fees ?? 0, cls: 'bg-[var(--chart-3)]' },
    { key: 'imposto', label: 'Imposto', value: t.tax ?? 0, cls: 'bg-[var(--chart-4)]' },
    { key: 'sobra', label: 'Sobrou', value: Math.max(0, left ?? 0), cls: 'bg-[var(--chart-1)]' },
  ]
  const total = parts.reduce((s, p) => s + Math.max(0, p.value), 0)
  return (
    <section aria-label="Composição" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <h2 className="font-semibold">Para onde foi a receita</h2>
      {total > 0 ? (
        <div className="flex h-4 w-full overflow-hidden rounded" aria-hidden="true">
          {parts.map((p) => <div key={p.key} className={p.cls} style={{ width: `${(Math.max(0, p.value) / total) * 100}%` }} />)}
        </div>
      ) : null}
      <table className="w-full max-w-xl tabular-nums">
        <caption className="sr-only">Composição do resultado</caption>
        <tbody>
          <tr>
            <td className="py-1">Receita na conta{outside ? <span className="block text-xs text-muted-foreground">Receita total {formatMoney(t.revenue)}, {outside}</span> : null}</td>
            <td className="py-1 text-right align-top">{money(t.composedRevenue ?? t.revenue)}</td>
          </tr>
          <tr className="border-t border-border"><td className="py-1">− Custo</td><td className="py-1 text-right">{money(t.cost)}</td></tr>
          <tr className="border-t border-border">
            <td className="py-1">
              <details>
                <summary className="cursor-pointer">− Tarifas do canal (comissão, tarifa fixa, frete…)</summary>
                <ul className="mt-1 space-y-0.5 text-xs text-muted-foreground" aria-label="Tarifas por tipo">
                  {data.feesByKind.map((f) => <li key={f.kind}>{f.label}: {feesText(f.expected, f.best, mode)}</li>)}
                </ul>
              </details>
            </td>
            <td className="py-1 text-right align-top">{feesText(t.feesExpected, t.feesBest, mode)}</td>
          </tr>
          <tr className="border-t border-border"><td className="py-1">− Imposto</td><td className="py-1 text-right">{money(t.tax)}</td></tr>
          <tr className="border-t border-border font-semibold"><td className="py-1">= Sobrou</td><td className={cn('py-1 text-right', (left ?? 0) < 0 && 'text-crit-ink')}>{leftoverText(t, mode)}</td></tr>
        </tbody>
      </table>
    </section>
  )
}

function Weeks({ data, mobile }: { data: ChannelResultDto; mobile: boolean }) {
  if (data.weeks.length === 0) return null
  const rows = data.weeks.map((w) => ({ semana: formatDate(w.weekStart).slice(0, 5), receita: w.revenue, ...(data.canSeeCost ? { sobra: w.leftoverBest ?? null } : {}) }))
  const series = data.canSeeCost
    ? [{ key: 'receita', label: 'Receita', fill: 'outline' as const }, { key: 'sobra', label: 'Sobrou', fill: 'solid' as const }]
    : [{ key: 'receita', label: 'Receita', fill: 'outline' as const }]
  return (
    <section aria-label="Resultado por semana" className="space-y-2 rounded-md border border-border bg-card p-3">
      <h2 className="font-semibold">Resultado por semana</h2>
      <ColumnChart title="Resultado por semana" data={rows} xKey="semana" xLabel="Semana de" series={series} format={(v) => formatMoney(v)}
        labelFormat={(v) => formatMoney(v, false)} height={220} tableLabel={SEE_AS_TABLE} defaultTableOpen={mobile} />
    </section>
  )
}

function Pager({ page, total, onPage }: { page: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE))
  if (pages < 2) return null
  return (
    <nav aria-label="Páginas" className="flex items-center justify-between gap-2 text-sm">
      <button type="button" className={secondary} disabled={page <= 1} onClick={() => onPage(page - 1)}>Anterior</button>
      <span className="tabular-nums">Página {page} de {pages}</span>
      <button type="button" className={secondary} disabled={page >= pages} onClick={() => onPage(page + 1)}>Próxima</button>
    </nav>
  )
}

function ViewLoading() {
  return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-10" /><Skeleton className="h-10" /></div>
}

function ViewError({ onRetry }: { onRetry: () => void }) {
  return <ErrorState title={RESULT_ERROR} message="Tente de novo; os totais acima continuam valendo." onRetry={onRetry} />
}

type Col<T> = { key: string; label: string; cell: (row: T) => ReactNode; numeric?: boolean; cost?: boolean }

/** Tabela no computador; a 400 px (celular), cartões (CA 22). */
function ResultTable<T>({ label, rows, cols, rowKey, mobile, canSeeCost }: { label: string; rows: T[]; cols: Col<T>[]; rowKey: (r: T) => string; mobile: boolean; canSeeCost: boolean }) {
  const visible = cols.filter((c) => canSeeCost || !c.cost)
  if (mobile) {
    return (
      <ul className="space-y-2" aria-label={label}>
        {rows.map((r) => (
          <li key={rowKey(r)} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
            {visible.map((c, i) => (
              <div key={c.key} className={cn('flex justify-between gap-2', i === 0 && 'font-semibold')}>
                {i === 0 ? null : <span className="text-muted-foreground">{c.label}</span>}
                <span className={cn(c.numeric && 'tabular-nums text-right')}>{c.cell(r)}</span>
              </div>
            ))}
          </li>
        ))}
      </ul>
    )
  }
  return (
    <div className="overflow-x-auto rounded-md border border-border bg-card">
      <table className="w-full text-sm">
        <caption className="sr-only">{label}</caption>
        <thead>
          <tr className="border-b border-border text-left text-xs text-muted-foreground">
            {visible.map((c) => <th key={c.key} scope="col" className={cn('px-3 py-2 font-normal', c.numeric && 'text-right')}>{c.label}</th>)}
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={rowKey(r)} className="border-b border-border last:border-0">
              {visible.map((c) => <td key={c.key} className={cn('px-3 py-2', c.numeric && 'text-right tabular-nums')}>{c.cell(r)}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function AccountsView({ from, to, account, mode, mobile, canSeeCost }: { from: string; to: string; account?: string; mode: ResultMode; mobile: boolean; canSeeCost: boolean }) {
  const q = useListChannelResultAccounts({ from, to, accountId: account })
  if (q.isPending) return <ViewLoading />
  if (q.isError || !q.data) return <ViewError onRetry={() => void q.refetch()} />
  if (q.data.length === 0) return <EmptyState title={RESULT_EMPTY} />
  const cols: Col<ChannelResultAccountRow>[] = [
    { key: 'conta', label: 'Conta', cell: (a) => `${a.channelName} — ${a.name}` },
    { key: 'pedidos', label: 'Pedidos', numeric: true, cell: (a) => a.totals.orders.toLocaleString('pt-BR') },
    { key: 'receita', label: 'Receita', numeric: true, cell: (a) => formatMoney(a.totals.revenue) },
    { key: 'custo', label: 'Custo', numeric: true, cost: true, cell: (a) => money(a.totals.cost) },
    { key: 'tarifas', label: 'Tarifas do canal', numeric: true, cost: true, cell: (a) => feesText(a.totals.feesExpected, a.totals.feesBest, mode) },
    { key: 'imposto', label: 'Imposto', numeric: true, cost: true, cell: (a) => money(a.totals.tax) },
    { key: 'sobra', label: 'Sobrou', numeric: true, cost: true, cell: (a) => leftoverText(a.totals, mode) },
    { key: 'estado', label: 'Estado', cost: true, cell: (a) => <span className="inline-flex flex-wrap items-center gap-1"><StageChip mode={mode} allFinal={a.totals.allFinal} />{confirmedPhrase(a.totals.confirmedPercent)}</span> },
    { key: 'anterior', label: 'Comparação', cell: (a) => previousPhrase(canSeeCost ? a.totals.leftoverBest : a.totals.revenue, canSeeCost ? a.previous.leftoverBest : a.previous.revenue) ?? '—' },
  ]
  return <ResultTable label="Resultado por conta" rows={q.data} cols={cols} rowKey={(a) => a.accountId} mobile={mobile} canSeeCost={canSeeCost} />
}

function ProductsView({ from, to, account, only, page, mode, mobile, onPage }: { from: string; to: string; account?: string; only?: string; page: number; mode: ResultMode; mobile: boolean; onPage: (p: number) => void }) {
  const q = useListChannelResultProducts({ from, to, accountId: account, only, page, pageSize: PAGE_SIZE })
  if (q.isPending) return <ViewLoading />
  if (q.isError || !q.data) return <ViewError onRetry={() => void q.refetch()} />
  if (q.data.items.length === 0) return <EmptyState title={RESULT_EMPTY} />
  const cols: Col<ChannelResultProductRow>[] = [
    { key: 'produto', label: 'Produto', cell: (p) => <Link to="/app/catalogo/produtos/$id" params={{ id: p.productId }} className="font-semibold text-primary">{p.name}</Link> },
    { key: 'unidades', label: 'Unidades', numeric: true, cell: (p) => p.units.toLocaleString('pt-BR') },
    { key: 'receita', label: 'Receita', numeric: true, cell: (p) => formatMoney(p.revenue) },
    { key: 'custo', label: 'Custo', numeric: true, cost: true, cell: (p) => (p.noCost && p.cost == null ? NO_COST : money(p.cost)) },
    { key: 'tarifas', label: 'Tarifas do canal', numeric: true, cost: true, cell: (p) => feesText(p.feesExpected, p.feesBest, mode) },
    { key: 'imposto', label: 'Imposto', numeric: true, cost: true, cell: (p) => money(p.tax) },
    { key: 'sobra', label: 'Sobrou', numeric: true, cost: true, cell: (p) => leftoverText(p, mode) },
    { key: 'estado', label: 'Estado', cost: true, cell: (p) => <span className="inline-flex flex-wrap gap-1"><StageChip mode={mode} allFinal={p.allFinal} />{p.noCost ? <StatusChip tone="warn">{NO_COST}</StatusChip> : null}</span> },
  ]
  return (
    <div className="space-y-2">
      <p className="inline-flex items-center text-xs text-muted-foreground">As tarifas e o imposto do pedido são divididos pelo valor de cada linha.<Dica nome="Rateio por produto" texto={RESULT_DICAS.rateio} /></p>
      <ResultTable label="Resultado por produto" rows={q.data.items} cols={cols} rowKey={(p) => p.productId} mobile={mobile} canSeeCost={q.data.canSeeCost} />
      <Pager page={q.data.page} total={q.data.total} onPage={onPage} />
    </div>
  )
}

function OrdersView({ from, to, account, only, page, mode, mobile, onPage }: { from: string; to: string; account?: string; only?: string; page: number; mode: ResultMode; mobile: boolean; onPage: (p: number) => void }) {
  const q = useListChannelResultOrders({ from, to, accountId: account, only, page, pageSize: PAGE_SIZE })
  if (q.isPending) return <ViewLoading />
  if (q.isError || !q.data) return <ViewError onRetry={() => void q.refetch()} />
  if (q.data.items.length === 0) return <EmptyState title={RESULT_EMPTY} />
  const leftover = (o: ChannelResultOrderRow) => leftoverText({ leftoverExpected: o.leftoverExpected, leftoverBest: o.leftoverFinal ?? o.leftoverExpected, pctExpected: o.pctExpected, pctBest: o.pctFinal ?? o.pctExpected }, mode)
  const cols: Col<ChannelResultOrderRow>[] = [
    { key: 'pedido', label: 'Pedido', cell: (o) => (o.salesOrderId ? <Link to="/app/loja/pedidos/$id" params={{ id: o.salesOrderId }} search={{ aba: 'canal' } as never} className="font-semibold text-primary tabular-nums">{o.number}</Link> : <span className="tabular-nums">{o.number}</span>) },
    { key: 'data', label: 'Data', cell: (o) => <span className="tabular-nums">{formatDate(o.date)}</span> },
    { key: 'receita', label: 'Receita', numeric: true, cell: (o) => formatMoney(o.revenue) },
    { key: 'custo', label: 'Custo', numeric: true, cost: true, cell: (o) => (o.noCost ? NO_COST : money(o.cost)) },
    { key: 'tarifas', label: 'Tarifas do canal', numeric: true, cost: true, cell: (o) => (o.feesToConfirm && !o.returnOnly ? FEES_TO_CONFIRM : feesText(o.feesExpected, o.feesFinal ?? o.feesExpected, mode)) },
    { key: 'imposto', label: 'Imposto', numeric: true, cost: true, cell: (o) => (o.taxState === 'Missing' ? MISSING_TAX : money(o.tax)) },
    { key: 'sobra', label: 'Sobrou', numeric: true, cost: true, cell: (o) => (o.noCost || o.leftoverExpected == null ? '—' : leftover(o)) },
    {
      key: 'estado', label: 'Estado', cost: true, cell: (o) => (
        <span className="inline-flex flex-wrap items-center gap-1">
          {o.returnOnly ? <StatusChip tone="neutral">Devolução</StatusChip> : <StageChip mode={mode} allFinal={o.stage === 'Final'} />}
          <TaxChip row={o} />
          {o.noCost ? <StatusChip tone="warn">{NO_COST}</StatusChip> : null}
          {o.payoutPending ? <StatusChip tone="warn">{PAYOUT_PENDING}</StatusChip> : null}
          {o.feesToConfirm && !o.returnOnly ? <StatusChip tone="warn">{FEES_TO_CONFIRM}</StatusChip> : null}
          {o.belowMinimum ? <StatusChip tone="crit">Abaixo do mínimo</StatusChip> : null}
          {o.noCost && o.noCostProductId ? <Link to="/app/catalogo/produtos/$id" params={{ id: o.noCostProductId }} className="text-xs font-semibold text-primary">{SEE_PRODUCT}</Link> : null}
        </span>
      ),
    },
  ]
  return (
    <div className="space-y-2">
      <ResultTable label="Resultado por pedido" rows={q.data.items} cols={cols} rowKey={(o) => `${o.channelOrderId}${o.returnOnly ? 'r' : ''}`} mobile={mobile} canSeeCost={q.data.canSeeCost} />
      <Pager page={q.data.page} total={q.data.total} onPage={onPage} />
    </div>
  )
}
