import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { BookOpen, ChevronDown, ChevronRight, ExternalLink, Truck, Warehouse } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { getListChannelListingsQueryKey, importChannelListings, useListChannelAccounts, useListChannelListings } from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, LinkTabCounts, ListingDto, ListingLinkDto, ListingsHeader, ListingsPageDto, ListingVariationDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime, formatMoney } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { AdoptionBatchBar, AdoptionBatches } from './AdoptionBatchActions'
import { ADOPTABLE_FILTER, ADOPTED, ADOPTION_DICAS } from './adoption'
import { accountTitle } from './channels'
import { DRAFTS_TAB } from './drafts'
import { DraftsView } from './DraftsView'
import { LinkBatchPanel } from './LinkBatchPanel'
import { LinkPanel, type LinkTarget } from './LinkPanel'
import { LinkSheetPanel } from './LinkSheetPanel'
import { HeldListingRequests, ListingBatchStatusBar, ListingSituationNotes, ListingStatusActions } from './ListingStatusActions'
import { PriceChip } from './PublishedPrice'
import { StockCell } from './PublishedStock'
import { STOCK, STOCK_DICAS } from './stock'
import {
  CATALOG_LABEL, CHANNEL_FULFILLMENT, CHECK_LINK, DESKTOP_ONLY, initialTab, LINK_DICAS, LINK_TABS, LINKS_ERROR_TITLE, LISTING_CHANGED_KIND, NEAR_LABEL, nextPendingTab, STOCK_BY_ORIGIN,
  weightPhrase, type LinkTab,
} from './links'
import {
  CREATE_HINT, EMPTY_LISTINGS_HINT, EMPTY_LISTINGS_TITLE, EMPTY_NO_ACCOUNT, LISTING_DICAS, LISTINGS_ERROR, listingLook, nextAfterImport, NO_PHOTO_HINT, PAGE_SIZE, safeChannelUrl,
  STATUS_FILTERS, variationLabel,
} from './listings'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'
const linkButton = 'inline-flex min-h-11 items-center text-sm font-semibold text-primary disabled:opacity-60'

export interface ListingFilters { q: string; novos: boolean; status: string; page: number; tab?: string; adotaveis?: boolean }

/**
 * Canais de venda → Anúncios (MKT-00e1 CA 15 e 16; MKT-00e2 CA 17, 20 e 21): o seletor de conta, as quatro abas de vínculo com contagem e a lista de anúncios
 * que a conta já tem no canal, sem foto. A conta, a aba e os filtros ficam na URL (o aviso "anúncios novos" chega aqui já filtrado). Sem conta, o vazio manda
 * conectar.
 */
export function ChannelListingsPage() {
  const search = useSearch({ strict: false }) as { conta?: string; q?: string; novos?: string; situacao?: string; pagina?: number; vinculo?: string; adotaveis?: string }
  const navigate = useNavigate()
  const accounts = useListChannelAccounts()
  const go = (next: { conta?: string } & Partial<ListingFilters>) => void navigate({
    to: '.', replace: true,
    search: {
      conta: next.conta ?? search.conta,
      q: (next.q ?? search.q) || undefined,
      novos: (next.novos ?? search.novos === '1') ? '1' : undefined,
      situacao: (next.status ?? search.situacao) || undefined,
      pagina: (next.page ?? search.pagina ?? 1) > 1 ? (next.page ?? search.pagina) : undefined,
      vinculo: (next.tab ?? search.vinculo) || undefined,
      adotaveis: (next.adotaveis ?? search.adotaveis === '1') ? '1' : undefined,
    },
  } as never)

  if (accounts.isPending) return <><PageHeading title="Anúncios" /><div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-12" /><Skeleton className="h-12" /></div></>
  if (accounts.isError || !accounts.data) return <><PageHeading title="Anúncios" /><ErrorState title="Não foi possível carregar as contas." message={LISTINGS_ERROR} onRetry={() => void accounts.refetch()} /></>
  if (accounts.data.length === 0) {
    return (
      <>
        <PageHeading title="Anúncios" description="Os anúncios que a sua conta já tem no canal de venda." />
        <EmptyState title={EMPTY_NO_ACCOUNT} description="A importação dos anúncios começa assim que a conta é conectada."
          action={<Link to="/app/canais/contas" className={secondary}>Conectar conta</Link>} />
      </>
    )
  }

  const chosen = accounts.data.find((a) => a.id === search.conta) ?? accounts.data.find((a) => a.status === 'Connected') ?? accounts.data[0]
  const filters: ListingFilters = { q: search.q ?? '', novos: search.novos === '1', status: search.situacao ?? '', page: search.pagina ?? 1, tab: search.vinculo === DRAFTS_TAB && !chosen.canPublish ? '' : (search.vinculo ?? ''), adotaveis: search.adotaveis === '1' }
  return (
    <>
      <PageHeading title="Anúncios"
        description={<span className="inline-flex items-center">Os anúncios que a sua conta já tem no canal de venda e o vínculo de cada um a um produto.<Dica nome="Vínculo" texto={LINK_DICAS.vinculo} /></span>} />
      <AccountPicker accounts={accounts.data} value={chosen.id} onChange={(id) => go({ conta: id, q: '', novos: false, status: '', page: 1, tab: '' })} />
      {chosen.canPublish ? <PublishSwitch drafts={filters.tab === DRAFTS_TAB} onChoose={(drafts) => go({ conta: chosen.id, q: '', novos: false, status: '', page: 1, tab: drafts ? DRAFTS_TAB : '' })} /> : null}
      {chosen.canPublish && filters.tab === DRAFTS_TAB ? <DraftsView key={chosen.id} accountId={chosen.id} /> : (
        <ListingsView key={chosen.id} accountId={chosen.id} filters={filters}
          onFilters={(f) => go({ conta: chosen.id, q: f.q, novos: f.novos, status: f.status, page: f.page, tab: f.tab ?? '', adotaveis: f.adotaveis ?? false })} />
      )}
    </>
  )
}

/** MKT-06a CA 15: "Anúncios do canal" ou "A publicar" (as fichas), só quando a conta publica pelo sistema. A escolha fica na URL (`vinculo=publicar`). */
function PublishSwitch({ drafts, onChoose }: { drafts: boolean; onChoose: (drafts: boolean) => void }) {
  const tab = (active: boolean) => `inline-flex min-h-11 items-center border-b-2 px-3 text-sm font-semibold ${active ? 'border-primary text-foreground' : 'border-transparent text-muted-foreground'}`
  return (
    <div role="tablist" aria-label="Anúncios" className="mb-3 flex gap-1 border-b border-border">
      <button type="button" role="tab" aria-selected={!drafts} className={tab(!drafts)} onClick={() => onChoose(false)}>Anúncios do canal</button>
      <button type="button" role="tab" aria-selected={drafts} className={tab(drafts)} onClick={() => onChoose(true)}>A publicar</button>
    </div>
  )
}

function AccountPicker({ accounts, value, onChange }: { accounts: ChannelAccountSummary[]; value: string; onChange: (id: string) => void }) {
  if (accounts.length < 2) return null
  return (
    <label className="mb-3 flex max-w-md flex-col gap-1 text-sm font-semibold">
      Conta
      <select value={value} onChange={(e) => onChange(e.target.value)} className={input}>
        {accounts.map((a) => <option key={a.id} value={a.id}>{accountTitle(a)}</option>)}
      </select>
    </label>
  )
}

type Panel = { kind: 'link'; target: LinkTarget } | { kind: 'batch' } | { kind: 'sheet' } | null

/**
 * A lista de anúncios de uma conta, usada na tela de Anúncios e na aba da conta. Filtros, abas, contagens e paginação são do servidor; enquanto a importação roda a
 * lista se atualiza sozinha. "Importar anúncios" e as ações de vínculo só aparecem com `marketplaces.edit` e ficam indisponíveis, com o motivo, quando a conta
 * não está conectada. Sem aba na URL (e sem filtro), abre na primeira aba com contagem maior que zero.
 */
export function ListingsView({ accountId, filters, onFilters }: { accountId: string; filters: ListingFilters; onFilters: (next: ListingFilters) => void }) {
  const filtered = !!filters.q || filters.novos || !!filters.status || !!filters.adotaveis
  const [auto, setAuto] = useState<LinkTab | null>(null)
  const tab = (filters.tab || auto || undefined) as LinkTab | undefined
  const params = { q: filters.q || undefined, new: filters.novos || undefined, status: filters.status || undefined, adoptable: filters.adotaveis || undefined, tab, page: filters.page, pageSize: PAGE_SIZE }
  const query = useListChannelListings(accountId, params, { query: { refetchInterval: (q) => (q.state.data?.header.importing ? 5000 : false) } })
  const client = useQueryClient()
  const canEdit = useCan('marketplaces.edit')
  const mobile = useMediaQuery(MOBILE)
  const [importing, setImporting] = useState(false)
  const [panel, setPanel] = useState<Panel>(null)
  const [justLinked, setJustLinked] = useState(false)
  // MKT-06f CA 10: os anúncios marcados para pausar, reativar ou encerrar de uma vez (só os da página aberta).
  const [selected, setSelected] = useState<string[]>([])
  const toggle = (listingId: string) => setSelected((s) => (s.includes(listingId) ? s.filter((x) => x !== listingId) : [...s, listingId]))
  const counts = query.data?.header.linkCounts

  // Sem aba escolhida, a primeira resposta decide a aba (ajuste de estado durante a renderização, sem efeito).
  if (!filters.tab && !auto && !filtered && counts) setAuto(initialTab(counts))

  // MKT-01c CA 20: a importação que estava rodando terminou nesta tela — oferece o próximo passo (ajuste de estado durante a renderização, sem efeito).
  const [wasImporting, setWasImporting] = useState(false)
  const [justImported, setJustImported] = useState(false)
  const importingNow = query.data?.header.importing ?? false
  if (query.data && importingNow !== wasImporting) {
    setWasImporting(importingNow)
    if (wasImporting && !importingNow) setJustImported(true)
  }

  const refresh = () => client.invalidateQueries({ queryKey: getListChannelListingsQueryKey(accountId).slice(0, 1) })
  const chooseTab = (next: LinkTab) => { setPanel(null); setJustLinked(false); setJustImported(false); onFilters({ ...filters, tab: next, page: 1 }) }

  const importNow = async () => {
    setImporting(true)
    try {
      await importChannelListings(accountId)
      notifySuccess('Importação pedida')
      await refresh()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível pedir a importação. Tente de novo.')
    } finally {
      setImporting(false)
    }
  }

  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-14" /><Skeleton className="h-14" /><Skeleton className="h-14" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Conta não encontrada.' : LINKS_ERROR_TITLE} message={notFound ? 'Ela pode não existir mais. Volte à lista de contas.' : LISTINGS_ERROR}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }

  const { header, items } = query.data
  const blocked = header.importBlockedReason ?? null
  const readOnly = header.linkReadOnlyReason ?? null
  const canLink = canEdit && !readOnly
  const label = header.lastImportAt ? 'Importar anúncios de novo' : 'Importar anúncios'
  const createUrl = safeChannelUrl(header.createListingUrl)
  const total = header.linkCounts.unlinked + header.linkCounts.suggested + header.linkCounts.linked + header.linkCounts.withIssue
  const weight = weightPhrase(header.unlinkedWeight)
  const afterImport = justImported ? nextAfterImport(header.linkCounts) : null
  const closePanel = (open: boolean) => { if (!open) setPanel(null) }
  const done = async (message: string) => {
    setPanel(null)
    setJustLinked(message === 'Anúncio vinculado' || message === 'Vínculo trocado')
    await refresh()
  }
  return (
    <section aria-label="Anúncios da conta" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">
          {header.lastImportAt ? <>Última importação: <span className="tabular-nums">{formatDateTime(header.lastImportAt)}</span></> : 'Nenhuma importação ainda.'}
        </p>
        <div className="flex flex-wrap items-center gap-2">
          {createUrl ? <CreateLink url={createUrl} channelName={header.channelName} /> : null}
          {canEdit ? <button type="button" className={primary} disabled={importing || header.importing || !!blocked} title={blocked ?? undefined} onClick={() => void importNow()}>{label}</button> : null}
        </div>
      </div>
      {blocked && canEdit ? <p className="text-sm text-muted-foreground">{blocked}</p> : null}
      {createUrl ? <p className="text-xs text-muted-foreground">{CREATE_HINT}</p> : null}
      {header.importing ? <p role="status" className="rounded-md border border-border bg-card px-3 py-2 text-sm">Importando os anúncios… <span className="tabular-nums">{header.importedSoFar}</span> até agora</p> : null}
      {afterImport ? (
        <div role="status" className="flex flex-wrap items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
          <span>Importação concluída. Próximo passo:</span>
          <button type="button" className={linkButton} onClick={() => chooseTab(afterImport.tab)}>{afterImport.label}</button>
        </div>
      ) : null}
      {total > 0 ? <LinkTabs counts={header.linkCounts} current={tab} onChoose={chooseTab} /> : null}
      {weight ? <p className="text-sm font-semibold">{weight}</p> : null}
      {readOnly && total > 0 ? <p className="text-sm text-muted-foreground">Vínculos só para consulta. {readOnly}</p> : null}
      {justLinked && tab !== 'unlinked' && header.linkCounts.unlinked > 0 ? (
        <div className="flex flex-wrap items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
          <span>Próximo passo: ainda há <span className="tabular-nums">{header.linkCounts.unlinked}</span> sem vínculo.</span>
          <button type="button" className={linkButton} onClick={() => chooseTab('unlinked')}>Ver anúncios sem vínculo</button>
        </div>
      ) : null}
      {total > 0 ? (
        <div className="flex flex-wrap items-center gap-2">
          {mobile ? <p className="text-sm text-muted-foreground">Vincular em lote e pela planilha: {DESKTOP_ONLY}</p> : (
            <>
              {canLink && header.linkCounts.suggested > 0 ? <button type="button" className={primary} onClick={() => setPanel({ kind: 'batch' })}>Vincular sugestões</button> : null}
              <button type="button" className={secondary} onClick={() => setPanel({ kind: 'sheet' })}>Vincular pela planilha</button>
            </>
          )}
        </div>
      ) : null}
      <HeldListingRequests accountId={accountId} />
      <ListingBatchStatusBar accountId={accountId} selected={selected} onDone={() => setSelected([])} />
      {/* MKT-06i CA 14 a 16: adotar os marcados e o resultado dos lotes de adoção. */}
      <AdoptionBatchBar accountId={accountId} selected={selected} onDone={() => setSelected([])} />
      <AdoptionBatches accountId={accountId} />
      <Filters filters={filters} onFilters={onFilters} newCount={header.newCount} />
      {items.length === 0 ? (
        <EmptyList filters={filters} filtered={filtered} tab={tab} total={total} counts={header.linkCounts} onFilters={onFilters} onChooseTab={chooseTab}
          importAction={canEdit && !blocked ? <button type="button" className={primary} disabled={importing || header.importing} onClick={() => void importNow()}>Importar anúncios de novo</button> : null}
          createLink={createUrl ? <CreateLink url={createUrl} channelName={header.channelName} /> : null} />
      ) : (
        <>
          <ListingTable items={items} header={header} accountId={accountId} canLink={canLink} onLink={(target) => setPanel({ kind: 'link', target })} selected={selected} onToggle={toggle} />
          <Pager data={query.data} onPage={(page) => onFilters({ ...filters, page })} />
        </>
      )}
      <p className="text-xs text-muted-foreground">{NO_PHOTO_HINT}</p>
      <LinkPanel accountId={accountId} target={panel?.kind === 'link' ? panel.target : null} channelName={header.channelName} onOpenChange={closePanel} onDone={(m) => void done(m)} />
      <LinkBatchPanel accountId={accountId} open={panel?.kind === 'batch'} onOpenChange={closePanel} onChanged={() => void refresh()} onShowUnlinked={() => chooseTab('unlinked')} />
      <LinkSheetPanel accountId={accountId} open={panel?.kind === 'sheet'} readOnly={!canLink} onOpenChange={closePanel} onChanged={() => void refresh()} onShowUnlinked={() => chooseTab('unlinked')} />
    </section>
  )
}

/** As quatro abas-filtro com contagem do servidor (CA 20). */
function LinkTabs({ counts, current, onChoose }: { counts: LinkTabCounts; current?: LinkTab; onChoose: (tab: LinkTab) => void }) {
  return (
    <div role="tablist" aria-label="Vínculo dos anúncios" className="flex flex-wrap gap-1 border-b border-border">
      {LINK_TABS.map((t) => (
        <button key={t.value} type="button" role="tab" aria-selected={current === t.value} onClick={() => onChoose(t.value)}
          className="min-h-11 border-b-2 border-transparent px-3 py-2 text-sm font-semibold aria-selected:border-primary aria-selected:text-primary">
          {t.label} <span className="tabular-nums text-muted-foreground">({counts[t.count]})</span>
        </button>
      ))}
    </div>
  )
}

function EmptyList({ filters, filtered, tab, total, counts, onFilters, onChooseTab, importAction, createLink }: {
  filters: ListingFilters; filtered: boolean; tab?: LinkTab; total: number; counts: LinkTabCounts; onFilters: (next: ListingFilters) => void; onChooseTab: (tab: LinkTab) => void
  importAction: ReactNode; createLink: ReactNode
}) {
  if (filtered) {
    return <EmptyState title="Nenhum anúncio com esses filtros." description="Limpe os filtros para ver todos os anúncios."
      action={<button type="button" className={secondary} onClick={() => onFilters({ ...filters, q: '', novos: false, status: '', adotaveis: false, page: 1 })}>Limpar filtros</button>} />
  }
  if (total > 0 && tab) {
    const current = LINK_TABS.find((t) => t.value === tab)!
    const next = nextPendingTab(counts, tab)
    return <EmptyState title={current.empty} description={next ? `Ainda há ${counts[next.count]} em ${next.label}.` : undefined}
      action={next ? <button type="button" className={secondary} onClick={() => onChooseTab(next.value)}>Ver {next.label}</button> : undefined} />
  }
  return (
    <EmptyState title={EMPTY_LISTINGS_TITLE} description={EMPTY_LISTINGS_HINT}
      action={<div className="flex flex-wrap items-center justify-center gap-2">{importAction}{createLink}</div>} />
  )
}

function CreateLink({ url, channelName }: { url: string; channelName: string }) {
  return (
    <a href={url} target="_blank" rel="noopener noreferrer" className={secondary}>
      Criar anúncio no {channelName} (abre em outra aba)
      <ExternalLink aria-hidden="true" className="ml-1.5 size-3.5" />
    </a>
  )
}

function Filters({ filters, onFilters, newCount }: { filters: ListingFilters; onFilters: (next: ListingFilters) => void; newCount: number }) {
  const [term, setTerm] = useState(filters.q)
  return (
    <form className="flex flex-wrap items-end gap-2" role="search" onSubmit={(e) => { e.preventDefault(); onFilters({ ...filters, q: term.trim(), page: 1 }) }}>
      <label className="flex min-w-48 flex-1 flex-col gap-1 text-sm font-semibold">
        Buscar por título, SKU ou código do produto
        <input type="search" value={term} maxLength={80} onChange={(e) => setTerm(e.target.value)} className={input} />
      </label>
      <label className="flex flex-col gap-1 text-sm font-semibold">
        Situação
        <select value={filters.status} onChange={(e) => onFilters({ ...filters, status: e.target.value, page: 1 })} className={input}>
          {STATUS_FILTERS.map((s) => <option key={s.value} value={s.value}>{s.label}</option>)}
        </select>
      </label>
      <label className="flex min-h-11 items-center gap-2 text-sm font-semibold">
        <input type="checkbox" checked={filters.novos} onChange={(e) => onFilters({ ...filters, novos: e.target.checked, page: 1 })} />
        Só os novos<span className="tabular-nums text-muted-foreground">({newCount})</span><Dica nome="Anúncio novo" texto={LISTING_DICAS.novo} />
      </label>
      <label className="flex min-h-11 items-center gap-2 text-sm font-semibold">
        <input type="checkbox" checked={!!filters.adotaveis} onChange={(e) => onFilters({ ...filters, adotaveis: e.target.checked, tab: e.target.checked ? 'linked' : filters.tab, page: 1 })} />
        {ADOPTABLE_FILTER}<Dica nome={ADOPTABLE_FILTER} texto={ADOPTION_DICAS.adotar} />
      </label>
      <button type="submit" className={secondary}>Buscar</button>
    </form>
  )
}

const money = (v: number | null | undefined) => (v === null || v === undefined ? '—' : formatMoney(v))
const quantity = (v: number | null | undefined) => (v === null || v === undefined ? '—' : new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 }).format(v))

interface RowProps { canLink: boolean; onLink: (target: LinkTarget) => void; accountId: string; selected: string[]; onToggle: (listingId: string) => void }

function ListingTable({ items, header, canLink, onLink, accountId, selected, onToggle }: { items: ListingDto[]; header: ListingsHeader } & RowProps) {
  const sales = items.some((l) => l.soldUnits30d !== null && l.soldUnits30d !== undefined)
  return (
    <>
      <table className="hidden w-full text-sm md:table">
        <caption className="sr-only">Anúncios da conta</caption>
        <thead>
          <tr className="border-b border-border text-left text-xs uppercase text-muted-foreground">
            <th scope="col" className="w-8 py-2 pr-2 font-semibold"><span className="sr-only">Marcar</span></th>
            <th scope="col" className="py-2 pr-3 font-semibold">Anúncio</th>
            <th scope="col" className="py-2 pr-3 font-semibold">SKU</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Situação</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Vínculo</th>
            {sales ? <th scope="col" className="py-2 pr-3 text-right font-semibold">Vendidos em 30 dias</th> : null}
            <th scope="col" className="py-2 pr-3 text-right font-semibold">Quantidade no canal</th>
            <th scope="col" className="py-2 pr-3 text-right font-semibold"><span className="inline-flex items-center">Estoque publicado<Dica nome={STOCK.published} texto={STOCK_DICAS.publicado} /></span></th>
            <th scope="col" className="py-2 text-right font-semibold">Preço no canal</th>
          </tr>
        </thead>
        <tbody>{items.map((l) => <ListingRows key={l.id} listing={l} channelName={header.channelName} sales={sales} canLink={canLink} onLink={onLink} accountId={accountId} selected={selected} onToggle={onToggle} />)}</tbody>
      </table>
      <ul className="space-y-3 md:hidden">{items.map((l) => <ListingCard key={l.id} listing={l} channelName={header.channelName} canLink={canLink} onLink={onLink} accountId={accountId} selected={selected} onToggle={onToggle} />)}</ul>
    </>
  )
}

/** A situação (MKT-06f CA 13): o texto do servidor ("Pausado por você"), o pedido a caminho, "Alterado no canal" e as ações da situação. */
function Situation({ listing, accountId }: { listing: ListingDto; accountId: string }) {
  const { tone, label, Icon } = listingLook(listing.status)
  return (
    <div className="space-y-1">
      <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{listing.statusLabel || label}</StatusChip>
      <ListingSituationNotes listing={listing} />
      <ListingStatusActions accountId={accountId} listing={listing} />
    </div>
  )
}

function SelectBox({ listing, selected, onToggle }: { listing: ListingDto; selected: string[]; onToggle: (listingId: string) => void }) {
  if ((!listing.actions || listing.actions.length === 0) && !listing.adoptable) return null
  return <input type="checkbox" className="size-5" aria-label={`Marcar ${listing.title}`} checked={selected.includes(listing.id)} onChange={() => onToggle(listing.id)} />
}

/** "Abrir no {canal}" (MKT-01c CA 19): só endereço https já conferido pelo servidor, em outra aba e sem repassar a origem (noreferrer). */
function OpenInChannel({ url, channelName }: { url: string | null | undefined; channelName: string }) {
  const safe = safeChannelUrl(url)
  if (!safe) return null
  return <a href={safe} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-xs font-semibold text-primary hover:underline">Abrir no {channelName}<ExternalLink aria-hidden="true" className="size-3" /></a>
}

/** Chips do anúncio (MKT-01c CA 12 a 14): "Catálogo" e "Enviado pelo canal", sempre com texto e ícone, e o aviso de estoque por origem. */
function ListingMarks({ listing }: { listing: ListingDto }) {
  const adopted = listing.origin === 'Adopted'
  if (!listing.isCatalog && listing.fulfillment !== 'Channel' && !listing.stockByOrigin && !adopted) return null
  return (
    <div className="flex flex-wrap items-center gap-1">
      {adopted ? <StatusChip tone="info">{ADOPTED}</StatusChip> : null}
      {listing.isCatalog ? <span className="inline-flex items-center"><StatusChip tone="info"><BookOpen aria-hidden="true" className="size-3.5" />{CATALOG_LABEL}</StatusChip><Dica nome={CATALOG_LABEL} texto={LINK_DICAS.catalogo} /></span> : null}
      {listing.fulfillment === 'Channel' ? <span className="inline-flex items-center"><StatusChip tone="info"><Truck aria-hidden="true" className="size-3.5" />{CHANNEL_FULFILLMENT}</StatusChip><Dica nome={CHANNEL_FULFILLMENT} texto={LINK_DICAS.canal} /></span> : null}
      {listing.stockByOrigin ? <span className="inline-flex items-center text-xs text-muted-foreground"><Warehouse aria-hidden="true" className="mr-1 size-3.5" />{STOCK_BY_ORIGIN}<Dica nome={STOCK_BY_ORIGIN} texto={LINK_DICAS.origem} /></span> : null}
    </div>
  )
}

function Title({ listing, channelName }: { listing: ListingDto; channelName: string }) {
  return (
    <div className="space-y-0.5">
      <p className="font-semibold">{listing.title}{listing.isNew ? <StatusChip tone="info" className="ml-2">Novo</StatusChip> : null}</p>
      <p className="text-xs text-muted-foreground"><span className="tabular-nums">{listing.externalId}</span></p>
      <OpenInChannel url={listing.url} channelName={channelName} />
      <ListingMarks listing={listing} />
    </div>
  )
}

/**
 * O vínculo da linha (CA 5, 12 e 18): produto e quantidade, chip "Kit", sugestão com o motivo ("Quase igual: confira") ou a pendência, e a ação. Vínculo que não bate
 * mais com o anúncio (MKT-01c CA 9 e 11) mostra a pendência e a ação "Conferir vínculo".
 */
function LinkCell({ link, title, canLink, onLink }: { link: ListingLinkDto | null | undefined; title: string; canLink: boolean; onLink: () => void }) {
  if (!link) {
    return <div className="space-y-1"><span className="text-muted-foreground">Sem vínculo</span>{canLink ? <button type="button" className={`${linkButton} block`} aria-label={`Vincular ${title}`} onClick={onLink}>Vincular</button> : null}</div>
  }
  const suggested = link.status === 'Suggested'
  const changed = link.issueKind === LISTING_CHANGED_KIND
  const action = changed ? CHECK_LINK : suggested ? 'Vincular' : 'Trocar vínculo'
  return (
    <div className="space-y-1">
      <p><b className="tabular-nums">{link.productCode}</b> {link.productName}{link.unitsPerSale > 1 ? <span className="text-muted-foreground"> · <span className="tabular-nums">{link.unitsPerSale}</span> por venda</span> : null}</p>
      <div className="flex flex-wrap items-center gap-1">
        {link.isKit ? <StatusChip tone="info">Kit</StatusChip> : null}
        {link.issue ? <StatusChip tone="crit">{link.issue}</StatusChip> : null}
        {suggested ? (link.source === 'SkuNormalized'
          ? <span className="inline-flex items-center"><StatusChip tone="warn">{NEAR_LABEL}</StatusChip><Dica nome={NEAR_LABEL} texto={LINK_DICAS.quaseIgual} /></span>
          : <StatusChip tone="info">Sugestão: {link.reason}</StatusChip>) : null}
      </div>
      {canLink ? (
        <button type="button" className={linkButton} aria-label={`${changed ? CHECK_LINK + ' de' : suggested ? 'Vincular' : 'Trocar vínculo de'} ${title}`} onClick={onLink}>{action}</button>
      ) : null}
    </div>
  )
}

/** As variações que a tela mostra: as ativas e a que saiu do canal mas ainda tem vínculo (para "Conferir vínculo", MKT-01c CA 9). */
const shownVariations = (listing: ListingDto) => listing.variations.filter((v) => !v.removed || !!v.link)

/**
 * Anúncio com variações: linha-mãe recolhível e uma linha por variação, cada uma com o seu vínculo (CA 12; MKT-01c CA 19). O título é sempre texto: React nunca o
 * interpreta como HTML. O vínculo do anúncio inteiro que sobrou de antes das variações aparece na linha-mãe, com a pendência (MKT-01c CA 11).
 */
function ListingRows({ listing, channelName, sales, canLink, onLink, accountId, selected, onToggle }: { listing: ListingDto; channelName: string; sales: boolean } & RowProps) {
  const [open, setOpen] = useState(false)
  const variations = shownVariations(listing)
  const active = variations.filter((v) => !v.removed).length
  return (
    <>
      <tr className={`border-b border-border align-top${listing.changedInChannel ? ' border-l-4 border-l-warn' : ''}`}>
        <td className="py-2 pr-2"><SelectBox listing={listing} selected={selected} onToggle={onToggle} /></td>
        <td className="py-2 pr-3">
          <div className="flex items-start gap-1">
            {listing.hasVariations ? (
              <button type="button" aria-expanded={open} aria-label={`${open ? 'Recolher' : 'Mostrar'} as variações de ${listing.title}`} onClick={() => setOpen(!open)} className="mt-0.5 grid size-6 place-items-center rounded hover:bg-muted">
                {open ? <ChevronDown aria-hidden="true" className="size-4" /> : <ChevronRight aria-hidden="true" className="size-4" />}
              </button>
            ) : null}
            <div className="min-w-0">
              <Title listing={listing} channelName={channelName} />
              {listing.hasVariations ? <p className="text-xs text-muted-foreground">{active} {active === 1 ? 'variação' : 'variações'}<Dica nome="Variação" texto={LISTING_DICAS.variacao} /></p> : null}
            </div>
          </div>
        </td>
        <td className="py-2 pr-3">{listing.sellerSku ?? '—'}</td>
        <td className="py-2 pr-3"><Situation listing={listing} accountId={accountId} /></td>
        <td className="py-2 pr-3">
          {listing.hasVariations && !listing.link ? <span className="text-xs text-muted-foreground">Por variação</span> : <LinkCell link={listing.link} title={listing.title} canLink={canLink} onLink={() => onLink({ listing })} />}
        </td>
        {sales ? <td className="py-2 pr-3 text-right tabular-nums">{quantity(listing.soldUnits30d)}</td> : null}
        <td className="py-2 pr-3 text-right tabular-nums">{listing.hasVariations ? '' : quantity(listing.channelQuantity)}</td>
        <td className="py-2 pr-3 text-right">{listing.hasVariations ? '' : <StockCell line={listing.stock} accountId={accountId} listingId={listing.id} />}</td>
        <td className="py-2 text-right tabular-nums">{listing.hasVariations ? '' : <>{money(listing.channelPrice)}{listing.price ? <span className="mt-1 block"><PriceChip state={listing.price.state} /></span> : null}</>}</td>
      </tr>
      {open || (!listing.hasVariations && variations.length > 0) ? variations.map((v) => (
        <tr key={v.id} className="border-b border-border bg-muted/40 align-top">
          <td className="py-2 pr-2" />
          <td className="py-2 pl-9 pr-3 text-sm"><VariationName variation={v} /></td>
          <td className="py-2 pr-3">{v.sellerSku ?? '—'}</td>
          <td className="py-2 pr-3" />
          <td className="py-2 pr-3"><LinkCell link={v.link} title={`${listing.title} (${variationLabel(v)})`} canLink={canLink} onLink={() => onLink({ listing, variation: v })} /></td>
          {sales ? <td className="py-2 pr-3" /> : null}
          <td className="py-2 pr-3 text-right tabular-nums">{v.removed ? '' : quantity(v.channelQuantity)}</td>
          <td className="py-2 pr-3 text-right">{v.removed ? '' : <StockCell line={v.stock} accountId={accountId} listingId={listing.id} />}</td>
          <td className="py-2 text-right tabular-nums">{v.removed ? '' : <>{money(v.channelPrice)}{v.price ? <span className="mt-1 block"><PriceChip state={v.price.state} /></span> : null}</>}</td>
        </tr>
      )) : null}
    </>
  )
}

/** A variação em texto ("Azul · M"); a que saiu do canal ganha o chip "Saiu do canal". */
function VariationName({ variation }: { variation: ListingVariationDto }) {
  return (
    <span className="inline-flex flex-wrap items-center gap-1">
      <span className="sr-only">Variação: </span>{variationLabel(variation)}
      {variation.removed ? <StatusChip tone="neutral">Saiu do canal</StatusChip> : null}
    </span>
  )
}

function ListingCard({ listing, channelName, canLink, onLink, accountId, selected, onToggle }: { listing: ListingDto; channelName: string } & RowProps) {
  const [open, setOpen] = useState(false)
  const variations = shownVariations(listing)
  const active = variations.filter((v) => !v.removed).length
  const showVariations = listing.hasVariations ? open : variations.length > 0
  return (
    <li className={`space-y-2 rounded-md border border-border bg-card p-3${listing.changedInChannel ? ' border-l-4 border-l-warn' : ''}`}>
      <div className="flex items-start justify-between gap-2"><Situation listing={listing} accountId={accountId} /><SelectBox listing={listing} selected={selected} onToggle={onToggle} /></div>
      <Title listing={listing} channelName={channelName} />
      <dl className="grid grid-cols-3 gap-2 text-sm">
        <div><dt className="text-xs text-muted-foreground">SKU</dt><dd>{listing.sellerSku ?? '—'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Quantidade</dt><dd className="tabular-nums">{listing.hasVariations ? '' : quantity(listing.channelQuantity)}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Preço</dt><dd className="tabular-nums">{listing.hasVariations ? '' : money(listing.channelPrice)}</dd>{!listing.hasVariations && listing.price ? <dd className="mt-1"><PriceChip state={listing.price.state} /></dd> : null}</div>
      </dl>
      {listing.hasVariations ? null : <div className="text-sm"><span className="block text-xs text-muted-foreground">{STOCK.published}</span><StockCell line={listing.stock} accountId={accountId} listingId={listing.id} /></div>}
      {listing.soldUnits30d !== null && listing.soldUnits30d !== undefined ? <p className="text-xs text-muted-foreground">Vendidos em 30 dias: <span className="tabular-nums">{quantity(listing.soldUnits30d)}</span></p> : null}
      {listing.hasVariations && !listing.link ? null : <div className="text-sm"><LinkCell link={listing.link} title={listing.title} canLink={canLink} onLink={() => onLink({ listing })} /></div>}
      {listing.hasVariations ? (
        <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className="min-h-11 text-sm font-semibold text-primary">
          {open ? 'Recolher variações' : `Mostrar ${active} ${active === 1 ? 'variação' : 'variações'}`}
        </button>
      ) : null}
      {showVariations ? (
        <ul aria-label={`Variações de ${listing.title}`} className="space-y-2">
          {variations.map((v) => (
            <li key={v.id} className="space-y-1 rounded-md border border-border bg-muted/40 p-2 text-sm">
              <VariationName variation={v} />
              <span className="block text-xs text-muted-foreground">SKU {v.sellerSku ?? '—'}{v.removed ? null : <> · <span className="tabular-nums">{quantity(v.channelQuantity)}</span> · <span className="tabular-nums">{money(v.channelPrice)}</span></>}</span>
              {v.removed ? null : <StockCell line={v.stock} accountId={accountId} listingId={listing.id} />}
              {!v.removed && v.price ? <PriceChip state={v.price.state} /> : null}
              <LinkCell link={v.link} title={`${listing.title} (${variationLabel(v)})`} canLink={canLink} onLink={() => onLink({ listing, variation: v })} />
            </li>
          ))}
        </ul>
      ) : null}
    </li>
  )
}

function Pager({ data, onPage }: { data: ListingsPageDto; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))
  if (pages <= 1) return <p className="text-xs text-muted-foreground"><span className="tabular-nums">{data.total}</span> {data.total === 1 ? 'anúncio' : 'anúncios'}</p>
  return (
    <nav aria-label="Páginas de anúncios" className="flex items-center justify-between gap-2 text-sm">
      <button type="button" className={secondary} disabled={data.page <= 1} onClick={() => onPage(data.page - 1)}>Anterior</button>
      <span>Página <span className="tabular-nums">{data.page}</span> de <span className="tabular-nums">{pages}</span> (<span className="tabular-nums">{data.total}</span> anúncios)</span>
      <button type="button" className={secondary} disabled={data.page >= pages} onClick={() => onPage(data.page + 1)}>Próxima</button>
    </nav>
  )
}
