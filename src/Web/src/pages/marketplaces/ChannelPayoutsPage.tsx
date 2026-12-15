import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getListChannelPayoutsQueryKey, getListChannelPayoutWeeksQueryKey, importChannelPayouts, uploadChannelPayoutFile, useGetChannelPayoutOverview, useListChannelPayoutForecast,
  useListChannelPayouts, useListChannelPayoutWeeks,
} from '@/api/generated/bemaqui'
import type { PayoutAccountState, PayoutListRow, PayoutOverviewDto, PayoutWeekRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { UrlTabs } from '@/components/ui/url-tabs'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDate, formatMoney } from '@/lib/format'
import { useNavigation } from '@/navigation/navigation-context'
import { PageHeading } from '@/shell/PageHeading'
import { ConfirmManyBar } from './ChannelPayoutConfirm'
import {
  ALREADY_IMPORTED, BY_PAYOUT, BY_WEEK, coveragePhrase, DESKTOP_ONLY, duplicatesText, OPENS_NEW_TAB, REPORT_GENERATING, UNREADABLE, FORECAST_EMPTY, FORECAST_TAB, CONFIRM_DICAS, CONFIRM_NONE, NEXT_STEP_CONFIRM, NOT_READY, OPEN_EXISTING, outcomeMessage,
  PAYOUT_DICAS, PAYOUTS_EMPTY, SELECT_NO_DIFFERENCE, PAYOUTS_ERROR, PAYOUTS_TAB, PAYOUTS_TITLE, READ_NOW, RETRY, SEND_FILE, SET_RECEIVING, signedMoney, situationLook, uploadedSeal, weekLabel,
} from './payouts'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'
const PAGE_SIZE = 25

export type PayoutsSearch = { conta?: string; visao?: string; semana?: string; situacao?: string; pagina?: number; aba?: string }

/**
 * Canais de venda → Repasses (MKT-00m1 CA 3, 13, 15 e 19): a Previsão (títulos contra o canal por data) e os Repasses por semana ou por repasse. Importar e conferir
 * é só leitura; a baixa e as despesas entram só em "Confirmar repasse" (MKT-00m2). Sem "Onde o dinheiro cai" (ou sem o Financeiro), só a Previsão e o aviso com o link para o parâmetro.
 */
export function ChannelPayoutsPage() {
  const overview = useGetChannelPayoutOverview()
  const data = overview.data
  return (
    <>
      <PageHeading title={PAYOUTS_TITLE}
        description={<span className="inline-flex items-center">O que o canal repassou contra o que você esperava, pedido a pedido. Nada é baixado nem lançado até alguém confirmar o repasse.<Dica nome="Repasse" texto={PAYOUT_DICAS.repasse} /></span>} />
      {overview.isPending ? (
        <div className="space-y-3" aria-busy="true" aria-label="Carregando os repasses"><Skeleton className="h-16" /><Skeleton className="h-48" /></div>
      ) : overview.isError || !data ? (
        <ErrorState title={PAYOUTS_ERROR} message="Verifique a conexão e tente de novo." onRetry={() => void overview.refetch()} />
      ) : data.accounts.length === 0 ? (
        <EmptyState title="Nenhuma conta do canal conectada." description="Conecte uma conta para ver a previsão e os repasses." action={<Link to="/app/canais/contas" className={secondary}>Ver as contas</Link>} />
      ) : (
        <PayoutsBody overview={data} />
      )}
    </>
  )
}

function PayoutsBody({ overview }: { overview: PayoutOverviewDto }) {
  const notReady = overview.accounts.filter((a) => !a.ready)
  const tabs = [{ id: 'previsao', label: FORECAST_TAB, content: <ForecastTab /> }]
  if (overview.anyReady) tabs.push({ id: 'repasses', label: PAYOUTS_TAB, content: <PayoutsTab overview={overview} /> })
  return (
    <div className="space-y-4">
      {notReady.length > 0 ? <NotReadyNotice accounts={notReady} /> : null}
      {overview.anyReady && overview.canImport ? <ImportActions overview={overview} /> : null}
      <UrlTabs label="Repasses" help={false} fallback={overview.anyReady ? 'repasses' : 'previsao'} tabs={tabs} />
    </div>
  )
}

/** CA 3: o aviso com o link para o parâmetro, uma linha por conta sem a conferência pronta. */
export function NotReadyNotice({ accounts }: { accounts: PayoutAccountState[] }) {
  return (
    <div role="status" className="space-y-2 rounded-md border border-warn-soft bg-card p-4 text-sm">
      <p className="font-semibold">{NOT_READY}<Dica nome="Onde o dinheiro cai" texto={PAYOUT_DICAS.onde} /></p>
      <ul className="space-y-1">
        {accounts.map((a) => (
          <li key={a.accountId} className="flex flex-wrap items-center gap-2">
            <span>{a.name}</span>
            <Link to="/app/canais/contas/$id" params={{ id: a.accountId }} search={{ aba: 'parametros' } as never} className="font-semibold text-primary">{SET_RECEIVING}</Link>
          </li>
        ))}
      </ul>
    </div>
  )
}

/** "Enviar o relatório do canal" e "Ler os repasses agora" (CA 4 e 19); no celular, o envio de arquivo fica "Disponível no computador". */
function ImportActions({ overview }: { overview: PayoutOverviewDto }) {
  const ready = overview.accounts.filter((a) => a.ready)
  const [accountId, setAccountId] = useState(ready[0]?.accountId ?? '')
  const account = ready.find((a) => a.accountId === accountId) ?? ready[0]
  const mobile = useMediaQuery(MOBILE)
  const client = useQueryClient()
  const navigate = useNavigate()
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [existing, setExisting] = useState<string | null>(null)
  const [unreadable, setUnreadable] = useState(false)
  if (!account) return null

  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getListChannelPayoutWeeksQueryKey() })
    await client.invalidateQueries({ queryKey: getListChannelPayoutsQueryKey() })
  }
  const send = async (file: File | undefined) => {
    if (!file) return
    setMessage(null)
    setExisting(null)
    setUnreadable(false)
    if (file.size > overview.maxFileBytes) {
      setMessage(`O arquivo precisa ter até ${Math.floor(overview.maxFileBytes / 1024 / 1024)} MB.`)
      return
    }
    setBusy(true)
    try {
      const result = await uploadChannelPayoutFile(account.accountId, { file })
      await refresh()
      const dropped = result.duplicatesDropped ?? 0
      notifySuccess(dropped > 0 ? `${outcomeMessage(result.outcome, result.number)} (${duplicatesText(dropped)})` : outcomeMessage(result.outcome, result.number))
      void navigate({ to: '/app/canais/repasses/$id', params: { id: result.importId } })
    } catch (e) {
      if (e instanceof ApiError && e.code === 'payout_already_imported') {
        setMessage(ALREADY_IMPORTED)
        setExisting(typeof e.data.importId === 'string' ? e.data.importId : null)
      } else if (e instanceof ApiError && e.code === 'payout_unreadable' && account.channelName) {
        setMessage(UNREADABLE(account.channelName))
        setUnreadable(true)
      } else setMessage(e instanceof ApiError ? e.message : 'O relatório do canal não pôde ser lido: tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const readNow = async () => {
    setMessage(null)
    setBusy(true)
    try {
      await importChannelPayouts(account.accountId)
      notifySuccess('Leitura dos repasses pedida. Os repasses aparecem aqui em alguns minutos.')
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível pedir a leitura. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <section aria-label="Importar repasses" className="flex flex-wrap items-end gap-3 rounded-md border border-border bg-card p-4">
      {ready.length > 1 ? (
        <label className="flex flex-col gap-1 text-sm font-medium">Conta
          <select className={input} value={account.accountId} onChange={(e) => setAccountId(e.target.value)}>
            {ready.map((a) => <option key={a.accountId} value={a.accountId}>{a.name}</option>)}
          </select>
        </label>
      ) : null}
      {account.reportGenerating ? <StatusChip tone="info">{REPORT_GENERATING}</StatusChip> : null}
      {account.readsByApi ? <button type="button" className={secondary} disabled={busy} onClick={() => void readNow()}>{READ_NOW}</button> : null}
      {mobile ? (
        <span className="text-sm text-muted-foreground">{SEND_FILE}: {DESKTOP_ONLY}</span>
      ) : account.acceptsFile ? (
        <label className="flex flex-col gap-1 text-sm font-medium">{SEND_FILE}
          <input type="file" accept=".csv,text/csv" disabled={busy} onChange={(e) => { void send(e.target.files?.[0]); e.target.value = '' }} className="text-sm" />
        </label>
      ) : null}
      <p role="alert" className="w-full text-sm text-crit-ink empty:hidden">
        {message}
        {existing ? <> <Link to="/app/canais/repasses/$id" params={{ id: existing }} className="font-semibold text-primary">{OPEN_EXISTING}</Link></> : null}
        {unreadable && account.reportPageUrl ? <> <a href={account.reportPageUrl} target="_blank" rel="noopener noreferrer" className="font-semibold text-primary">Abrir os relatórios do canal {OPENS_NEW_TAB}</a></> : null}
      </p>
    </section>
  )
}

function ForecastTab() {
  const query = useListChannelPayoutForecast({})
  if (query.isPending) return <div className="mt-4" aria-busy="true" aria-label="Carregando a previsão"><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) return <ErrorState className="mt-4" title="Não foi possível carregar a previsão." onRetry={() => void query.refetch()} />
  if (query.data.length === 0) return <EmptyState className="mt-4" title={FORECAST_EMPTY} action={<Link to="/app/canais/pedidos" className={secondary}>Ver os pedidos do canal</Link>} />
  return (
    <ul className="mt-4 divide-y divide-border rounded-md border border-border bg-card">
      {query.data.map((r) => (
        <li key={`${r.date}-${r.accountId}`} className="flex flex-wrap items-center justify-between gap-2 p-3 text-sm">
          <span className="font-semibold tabular-nums">{formatDate(r.date)}</span>
          <span>{r.accountName}</span>
          <span className="tabular-nums">{r.orders} {r.orders === 1 ? 'pedido' : 'pedidos'}</span>
          <span className="font-semibold tabular-nums">{formatMoney(r.net)}</span>
          {r.toConfirm ? <StatusChip tone="warn">Data a confirmar</StatusChip> : null}
        </li>
      ))}
    </ul>
  )
}

function PayoutsTab({ overview }: { overview: PayoutOverviewDto }) {
  const search = useSearch({ strict: false }) as PayoutsSearch
  const navigate = useNavigate()
  const go = (next: PayoutsSearch) => void navigate({ to: '.', replace: true, search: { ...search, ...next } as never })
  const byPayout = search.visao === 'repasse' || !!search.semana
  return (
    <div className="mt-4 space-y-3">
      <div className="flex flex-wrap items-end gap-3">
        <div role="group" aria-label="Visão" className="inline-flex rounded-md border border-border">
          <button type="button" aria-pressed={!byPayout} className="min-h-11 px-3 text-sm font-semibold aria-pressed:bg-muted" onClick={() => go({ visao: undefined, semana: undefined, situacao: undefined, pagina: undefined })}>{BY_WEEK}</button>
          <button type="button" aria-pressed={byPayout} className="min-h-11 px-3 text-sm font-semibold aria-pressed:bg-muted" onClick={() => go({ visao: 'repasse', pagina: undefined })}>{BY_PAYOUT}</button>
        </div>
        {overview.accounts.length > 1 ? (
          <label className="flex flex-col gap-1 text-sm font-medium">Conta
            <select className={input} value={search.conta ?? ''} onChange={(e) => go({ conta: e.target.value || undefined, pagina: undefined })}>
              <option value="">Todas</option>
              {overview.accounts.map((a) => <option key={a.accountId} value={a.accountId}>{a.name}</option>)}
            </select>
          </label>
        ) : null}
      </div>
      {byPayout ? <PayoutList search={search} onPage={(p) => go({ pagina: p })} onClearWeek={() => go({ semana: undefined })} onClearSituation={() => go({ situacao: undefined, pagina: undefined })} /> : <WeekList account={search.conta} onOpen={(w) => go({ semana: w, visao: 'repasse', pagina: undefined })} onConfirmView={() => go({ visao: 'repasse', situacao: 'NoDifference', pagina: undefined })} />}
    </div>
  )
}

function WeekList({ account, onOpen, onConfirmView }: { account?: string; onOpen: (weekStart: string) => void; onConfirmView: () => void }) {
  const query = useListChannelPayoutWeeks({ accountId: account })
  if (query.isPending) return <div aria-busy="true" aria-label="Carregando as semanas"><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) return <ErrorState title={PAYOUTS_ERROR} message={RETRY} onRetry={() => void query.refetch()} />
  if (query.data.length === 0) return <EmptyState title={PAYOUTS_EMPTY} action={<Link to="/app/canais/pedidos" className={secondary}>Ver os pedidos do canal</Link>} />
  const noDifference = query.data.reduce((sum, w) => sum + w.noDifference, 0)
  return (
    <>
      <ul className="space-y-2" aria-label="Repasses por semana">
        {query.data.map((w) => <WeekCard key={`${w.weekStart}-${w.accountId}`} week={w} onOpen={onOpen} />)}
      </ul>
      {noDifference > 0 ? (
        <p className="inline-flex flex-wrap items-center gap-2 text-sm">
          <button type="button" className="font-semibold text-primary" onClick={onConfirmView}>{NEXT_STEP_CONFIRM(noDifference)}</button>
          <span className="text-muted-foreground">Marque-os na visão por repasse.</span>
          <Dica nome="Sem diferença" texto={CONFIRM_DICAS.semDiferenca} />
        </p>
      ) : null}
    </>
  )
}

export function WeekCard({ week, onOpen }: { week: PayoutWeekRow; onOpen: (weekStart: string) => void }) {
  const coverage = coveragePhrase(week.confirmedPercent)
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <button type="button" className="text-left font-semibold text-primary" onClick={() => onOpen(week.weekStart)}>Semana de {weekLabel(week.weekStart, week.weekEnd)}</button>
        <span className="text-sm text-muted-foreground">{week.accountName}</span>
      </div>
      <dl className="mt-2 grid grid-cols-2 gap-2 text-sm sm:grid-cols-4">
        <div><dt className="text-muted-foreground">Esperado</dt><dd className="font-semibold tabular-nums">{formatMoney(week.expected)}</dd></div>
        <div><dt className="text-muted-foreground">Repassado</dt><dd className="font-semibold tabular-nums">{formatMoney(week.released)}</dd></div>
        <div><dt className="inline-flex items-center text-muted-foreground">Diferença<Dica nome="Diferença" texto={PAYOUT_DICAS.diferenca} /></dt><dd className="font-semibold tabular-nums">{signedMoney(week.difference)}</dd></div>
        <div><dt className="text-muted-foreground">Sem diferença</dt><dd className="tabular-nums">{week.noDifference} de {week.payouts}</dd></div>
      </dl>
      {coverage ? <p className="mt-2 text-sm">{coverage}</p> : null}
    </li>
  )
}

export function PayoutList({ search, onPage, onClearWeek, onClearSituation }: { search: PayoutsSearch; onPage: (page: number) => void; onClearWeek: () => void; onClearSituation: () => void }) {
  const page = search.pagina ?? 1
  const query = useListChannelPayouts({ accountId: search.conta, week: search.semana, situation: search.situacao, page, pageSize: PAGE_SIZE })
  const mobile = useMediaQuery(MOBILE)
  const can = useCanApprove()
  // CA 8: nada vem marcado ao abrir; só "Sem diferença" pode ser marcado; a 400 px, só leitura.
  const [selected, setSelected] = useState<Record<string, PayoutListRow>>({})
  if (query.isPending) return <div aria-busy="true" aria-label="Carregando os repasses"><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) return <ErrorState title={PAYOUTS_ERROR} message={RETRY} onRetry={() => void query.refetch()} />
  const data = query.data
  const selectable = can && !mobile
  const toggle = (p: PayoutListRow) => setSelected((s) => {
    const next = { ...s }
    if (next[p.id]) delete next[p.id]
    else next[p.id] = p
    return next
  })
  return (
    <>
      {search.semana ? (
        <p className="flex flex-wrap items-center gap-2 text-sm">Semana de {formatDate(search.semana)}<button type="button" className="font-semibold text-primary" onClick={onClearWeek}>Ver todas as semanas</button></p>
      ) : null}
      {search.situacao ? (
        <p className="flex flex-wrap items-center gap-2 text-sm">Só os repasses {situationLook(search.situacao).label.toLowerCase()}<button type="button" className="font-semibold text-primary" onClick={onClearSituation}>Ver todos</button></p>
      ) : null}
      {data.items.length === 0 ? <EmptyState title={search.situacao === 'NoDifference' ? CONFIRM_NONE : PAYOUTS_EMPTY} /> : (
        <ul className="space-y-2" aria-label="Repasses">
          {data.items.map((p) => <PayoutCard key={p.id} payout={p} selectable={selectable && p.situation === 'NoDifference'} checked={!!selected[p.id]} onToggle={() => toggle(p)} />)}
        </ul>
      )}
      {selectable ? <ConfirmManyBar selected={Object.values(selected)} onDone={() => setSelected({})} /> : null}
      {data.total > data.pageSize ? (
        <div className="flex items-center gap-2 text-sm">
          <button type="button" className={secondary} disabled={page <= 1} onClick={() => onPage(page - 1)}>Anterior</button>
          <span className="tabular-nums">Página {page} de {Math.ceil(data.total / data.pageSize)}</span>
          <button type="button" className={secondary} disabled={page * data.pageSize >= data.total} onClick={() => onPage(page + 1)}>Próxima</button>
        </div>
      ) : null}
    </>
  )
}

/** Quem aprova nos canais (a mesma regra do <Can>): só para mostrar a seleção; o servidor confere de novo. */
function useCanApprove() {
  const { all } = useNavigation()
  const module = all.find((m) => m.code === 'marketplaces')
  return !!module && !module.locked && module.actions.includes('approve')
}

export function PayoutCard({ payout, selectable = false, checked = false, onToggle }: { payout: PayoutListRow; selectable?: boolean; checked?: boolean; onToggle?: () => void }) {
  const look = situationLook(payout.situation)
  const seal = uploadedSeal(payout.source, payout.uploadedByName)
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-2">
        {selectable ? (
          <input type="checkbox" className="size-5" checked={checked} onChange={onToggle} aria-label={`${SELECT_NO_DIFFERENCE}: ${payout.number}`} />
        ) : null}
        <Link to="/app/canais/repasses/$id" params={{ id: payout.id }} className="font-semibold text-primary tabular-nums">{payout.number}</Link>
        <span className="text-sm tabular-nums">{formatDate(payout.periodTo)}</span>
        <span className="text-sm text-muted-foreground">{payout.accountName}</span>
        <StatusChip tone={look.tone}>{look.label}</StatusChip>
        {seal ? <StatusChip tone="neutral">{seal}</StatusChip> : null}
        {payout.lateMovements > 0 ? <StatusChip tone="warn">Movimentação depois da confirmação</StatusChip> : null}
      </div>
      <dl className="mt-2 grid grid-cols-3 gap-2 text-sm">
        <div><dt className="text-muted-foreground">Esperado</dt><dd className="font-semibold tabular-nums">{formatMoney(payout.expected)}</dd></div>
        <div><dt className="text-muted-foreground">Repassado</dt><dd className="font-semibold tabular-nums">{formatMoney(payout.released)}</dd></div>
        <div><dt className="text-muted-foreground">Diferença</dt><dd className="font-semibold tabular-nums">{signedMoney(payout.difference)}</dd></div>
      </dl>
    </li>
  )
}
