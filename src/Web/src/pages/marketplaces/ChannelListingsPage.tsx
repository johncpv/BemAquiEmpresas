import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { ChevronDown, ChevronRight, ExternalLink } from 'lucide-react'
import { useState } from 'react'
import { getListChannelListingsQueryKey, importChannelListings, useListChannelAccounts, useListChannelListings } from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ListingDto, ListingsHeader, ListingsPageDto, ListingVariationDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime, formatMoney } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { accountTitle } from './channels'
import {
  CREATE_HINT, EMPTY_LISTINGS_HINT, EMPTY_LISTINGS_TITLE, EMPTY_NO_ACCOUNT, LISTING_DICAS, LISTINGS_ERROR, listingLook, NO_PHOTO_HINT, PAGE_SIZE, safeChannelUrl, STATUS_FILTERS,
} from './listings'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'

export interface ListingFilters { q: string; novos: boolean; status: string; page: number }

/**
 * Canais de venda → Anúncios (MKT-00e1 CA 15 e 16): o seletor de conta e a lista de anúncios que a conta já tem no canal, sem foto. A conta e os filtros ficam na
 * URL (o aviso "anúncios novos" chega aqui já filtrado). Sem conta, o vazio manda conectar.
 */
export function ChannelListingsPage() {
  const search = useSearch({ strict: false }) as { conta?: string; q?: string; novos?: string; situacao?: string; pagina?: number }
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
  const filters: ListingFilters = { q: search.q ?? '', novos: search.novos === '1', status: search.situacao ?? '', page: search.pagina ?? 1 }
  return (
    <>
      <PageHeading title="Anúncios"
        description={<span className="inline-flex items-center">Os anúncios que a sua conta já tem no canal de venda.<Dica nome="Anúncio" texto={LISTING_DICAS.anuncio} /></span>} />
      <AccountPicker accounts={accounts.data} value={chosen.id} onChange={(id) => go({ conta: id, q: '', novos: false, status: '', page: 1 })} />
      <ListingsView key={chosen.id} accountId={chosen.id} filters={filters} onFilters={(f) => go({ conta: chosen.id, q: f.q, novos: f.novos, status: f.status, page: f.page })} />
    </>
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

/**
 * A lista de anúncios de uma conta, usada na tela de Anúncios e na aba da conta. Os filtros e a paginação são do servidor; enquanto a importação roda a lista
 * se atualiza sozinha. "Importar anúncios" só aparece com `marketplaces.edit` e fica indisponível, com o motivo, quando a conta não está conectada.
 */
export function ListingsView({ accountId, filters, onFilters }: { accountId: string; filters: ListingFilters; onFilters: (next: ListingFilters) => void }) {
  const params = { q: filters.q || undefined, new: filters.novos || undefined, status: filters.status || undefined, page: filters.page, pageSize: PAGE_SIZE }
  const query = useListChannelListings(accountId, params, { query: { refetchInterval: (q) => (q.state.data?.header.importing ? 5000 : false) } })
  const client = useQueryClient()
  const canEdit = useCan('marketplaces.edit')
  const [importing, setImporting] = useState(false)

  const importNow = async () => {
    setImporting(true)
    try {
      await importChannelListings(accountId)
      notifySuccess('Importação pedida')
      await client.invalidateQueries({ queryKey: getListChannelListingsQueryKey(accountId).slice(0, 1) })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível pedir a importação. Tente de novo.')
    } finally {
      setImporting(false)
    }
  }

  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-14" /><Skeleton className="h-14" /><Skeleton className="h-14" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Conta não encontrada.' : 'Não foi possível carregar os anúncios'} message={notFound ? 'Ela pode não existir mais. Volte à lista de contas.' : LISTINGS_ERROR}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }

  const { header, items } = query.data
  const filtered = !!filters.q || filters.novos || !!filters.status
  const blocked = header.importBlockedReason ?? null
  const label = header.lastImportAt ? 'Importar anúncios de novo' : 'Importar anúncios'
  const createUrl = safeChannelUrl(header.createListingUrl)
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
      <Filters filters={filters} onFilters={onFilters} newCount={header.newCount} />
      {items.length === 0 ? (
        <EmptyState
          title={filtered ? 'Nenhum anúncio com esses filtros.' : EMPTY_LISTINGS_TITLE}
          description={filtered ? 'Limpe os filtros para ver todos os anúncios.' : EMPTY_LISTINGS_HINT}
          action={filtered
            ? <button type="button" className={secondary} onClick={() => onFilters({ ...filters, q: '', novos: false, status: '', page: 1 })}>Limpar filtros</button>
            : (
              <div className="flex flex-wrap items-center justify-center gap-2">
                {canEdit && !blocked ? <button type="button" className={primary} disabled={importing || header.importing} onClick={() => void importNow()}>Importar anúncios de novo</button> : null}
                {createUrl ? <CreateLink url={createUrl} channelName={header.channelName} /> : null}
              </div>
            )} />
      ) : (
        <>
          <ListingTable items={items} header={header} />
          <Pager data={query.data} onPage={(page) => onFilters({ ...filters, page })} />
        </>
      )}
      <p className="text-xs text-muted-foreground">{NO_PHOTO_HINT}</p>
    </section>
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
        Buscar por título ou SKU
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
      <button type="submit" className={secondary}>Buscar</button>
    </form>
  )
}

const money = (v: number | null | undefined) => (v === null || v === undefined ? '—' : formatMoney(v))
const quantity = (v: number | null | undefined) => (v === null || v === undefined ? '—' : new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 }).format(v))

function ListingTable({ items, header }: { items: ListingDto[]; header: ListingsHeader }) {
  return (
    <>
      <table className="hidden w-full text-sm md:table">
        <caption className="sr-only">Anúncios da conta</caption>
        <thead>
          <tr className="border-b border-border text-left text-xs uppercase text-muted-foreground">
            <th scope="col" className="py-2 pr-3 font-semibold">Anúncio</th>
            <th scope="col" className="py-2 pr-3 font-semibold">SKU</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Situação</th>
            <th scope="col" className="py-2 pr-3 text-right font-semibold">Quantidade no canal</th>
            <th scope="col" className="py-2 text-right font-semibold">Preço no canal</th>
          </tr>
        </thead>
        <tbody>{items.map((l) => <ListingRows key={l.id} listing={l} channelName={header.channelName} />)}</tbody>
      </table>
      <ul className="space-y-3 md:hidden">{items.map((l) => <ListingCard key={l.id} listing={l} channelName={header.channelName} />)}</ul>
    </>
  )
}

function Situation({ status }: { status: string }) {
  const { tone, label, Icon } = listingLook(status)
  return <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
}

function ViewInChannel({ url, channelName }: { url: string | null | undefined; channelName: string }) {
  const safe = safeChannelUrl(url)
  if (!safe) return null
  return <a href={safe} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-xs font-semibold text-primary hover:underline">Ver no {channelName}<ExternalLink aria-hidden="true" className="size-3" /></a>
}

function Title({ listing, channelName }: { listing: ListingDto; channelName: string }) {
  return (
    <div className="space-y-0.5">
      <p className="font-semibold">{listing.title}{listing.isNew ? <StatusChip tone="info" className="ml-2">Novo</StatusChip> : null}</p>
      <p className="text-xs text-muted-foreground"><span className="tabular-nums">{listing.externalId}</span></p>
      <ViewInChannel url={listing.url} channelName={channelName} />
    </div>
  )
}

/** Anúncio com variações: linha-mãe recolhível e uma linha por variação (CA 15). O título é sempre texto: React nunca o interpreta como HTML. */
function ListingRows({ listing, channelName }: { listing: ListingDto; channelName: string }) {
  const [open, setOpen] = useState(false)
  const variations = listing.variations.filter((v) => !v.removed)
  return (
    <>
      <tr className="border-b border-border align-top">
        <td className="py-2 pr-3">
          <div className="flex items-start gap-1">
            {listing.hasVariations ? (
              <button type="button" aria-expanded={open} aria-label={`${open ? 'Recolher' : 'Mostrar'} as variações de ${listing.title}`} onClick={() => setOpen(!open)} className="mt-0.5 grid size-6 place-items-center rounded hover:bg-muted">
                {open ? <ChevronDown aria-hidden="true" className="size-4" /> : <ChevronRight aria-hidden="true" className="size-4" />}
              </button>
            ) : null}
            <div className="min-w-0">
              <Title listing={listing} channelName={channelName} />
              {listing.hasVariations ? <p className="text-xs text-muted-foreground">{variations.length} {variations.length === 1 ? 'variação' : 'variações'}<Dica nome="Variação" texto={LISTING_DICAS.variacao} /></p> : null}
            </div>
          </div>
        </td>
        <td className="py-2 pr-3">{listing.sellerSku ?? '—'}</td>
        <td className="py-2 pr-3"><Situation status={listing.status} /></td>
        <td className="py-2 pr-3 text-right tabular-nums">{listing.hasVariations ? '' : quantity(listing.channelQuantity)}</td>
        <td className="py-2 text-right tabular-nums">{listing.hasVariations ? '' : money(listing.channelPrice)}</td>
      </tr>
      {open ? variations.map((v) => (
        <tr key={v.id} className="border-b border-border bg-muted/40 align-top">
          <td className="py-2 pl-9 pr-3 text-sm"><VariationName variation={v} /></td>
          <td className="py-2 pr-3">{v.sellerSku ?? '—'}</td>
          <td className="py-2 pr-3" />
          <td className="py-2 pr-3 text-right tabular-nums">{quantity(v.channelQuantity)}</td>
          <td className="py-2 text-right tabular-nums">{money(v.channelPrice)}</td>
        </tr>
      )) : null}
    </>
  )
}

function VariationName({ variation }: { variation: ListingVariationDto }) {
  const text = variation.attributes.map((a) => `${a.name}: ${a.value}`).join(' · ')
  return <span>Variação: {text || variation.externalId}</span>
}

function ListingCard({ listing, channelName }: { listing: ListingDto; channelName: string }) {
  const [open, setOpen] = useState(false)
  const variations = listing.variations.filter((v) => !v.removed)
  return (
    <li className="space-y-2 rounded-md border border-border bg-card p-3">
      <div className="flex items-center justify-between gap-2"><Situation status={listing.status} /></div>
      <Title listing={listing} channelName={channelName} />
      <dl className="grid grid-cols-3 gap-2 text-sm">
        <div><dt className="text-xs text-muted-foreground">SKU</dt><dd>{listing.sellerSku ?? '—'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Quantidade</dt><dd className="tabular-nums">{listing.hasVariations ? '' : quantity(listing.channelQuantity)}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Preço</dt><dd className="tabular-nums">{listing.hasVariations ? '' : money(listing.channelPrice)}</dd></div>
      </dl>
      {listing.hasVariations ? (
        <>
          <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className="text-sm font-semibold text-primary">
            {open ? 'Recolher variações' : `Mostrar ${variations.length} ${variations.length === 1 ? 'variação' : 'variações'}`}
          </button>
          {open ? (
            <ul className="space-y-2 border-l-2 border-border pl-3">
              {variations.map((v) => (
                <li key={v.id} className="text-sm">
                  <VariationName variation={v} />
                  <span className="block text-xs text-muted-foreground">SKU {v.sellerSku ?? '—'} · <span className="tabular-nums">{quantity(v.channelQuantity)}</span> · <span className="tabular-nums">{money(v.channelPrice)}</span></span>
                </li>
              ))}
            </ul>
          ) : null}
        </>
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
