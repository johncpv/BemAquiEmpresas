import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import {
  bulkEditChannelListingBatch, createChannelListingBatch, getGetChannelListingBatchQueryKey, pauseChannelListingBatch, previewChannelListingBatch, publishChannelListingBatch,
  resumeChannelListingBatch, retryChannelListingDraft, useGetChannelListingBatch, useGetChannelListingDraftSpecs, useListChannelListingBatchCandidates,
} from '@/api/generated/bemaqui'
import type { ListChannelListingBatchCandidatesParams, ListingBatchDto, ListingBatchPreviewDto, ListingBatchRowDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime, formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import {
  BATCH_DICAS, BATCH_ERROR_MESSAGE, BATCH_STEPS, categoryChipTone, createLabel, EMPTY_SELECTION_TITLE, leftoverLabel, NEXT_FIX, NEXT_PUBLISHED, progressLabel, rowsOfTab,
  selectAll, sendStateLabel, stepOf, toggle, type BatchStep,
} from './batch'
import { CONDITIONS, draftStatusTone, issuesLabel, LISTING_TYPES, twoFactorNeed } from './drafts'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const field = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm'

const message = (e: unknown) => (e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')

/**
 * "Publicar vários" (MKT-06g CA 12): Escolher produtos → Revisar → Publicar → Resultado. Sem lote na URL, a pessoa escolhe os produtos e cria as fichas (job);
 * com lote, a grade revisa, publica respeitando os tetos da conta e mostra o resultado com o próximo passo.
 */
export function ListingBatchPage() {
  const search = useSearch({ strict: false }) as { conta?: string; lote?: string }
  const accountId = search.conta
  if (!accountId) {
    return (
      <EmptyState title="Escolha a conta para publicar vários." description='Em Anúncios → "A publicar", use "Publicar vários".'
        action={<Link to="/app/canais/anuncios" className={primary}>Abrir os anúncios</Link>} />
    )
  }
  return (
    <div className="space-y-4">
      <PageHeading title="Publicar vários" description="Escolha os produtos, revise as fichas em grade e publique de uma vez, dentro dos tetos da conta." />
      {search.lote ? <BatchView accountId={accountId} batchId={search.lote} /> : <><Steps step={0} /><SelectStep accountId={accountId} /></>}
    </div>
  )
}

function Steps({ step }: { step: BatchStep }) {
  return (
    <ol aria-label="Passos" className="flex flex-wrap gap-2 text-sm">
      {BATCH_STEPS.map((label, i) => (
        <li key={label} aria-current={i === step ? 'step' : undefined}
          className={cn('rounded-full border px-3 py-1', i === step ? 'border-primary bg-primary-soft font-semibold' : 'border-border text-muted-foreground')}>
          <span className="tabular-nums">{i + 1}.</span> {label}
        </li>
      ))}
    </ol>
  )
}

const NO_FILTERS: ListChannelListingBatchCandidatesParams = { withoutListing: true, withStock: false, withPhotos: false }

/** Passo 1 (CA 1): filtros, a contagem e "Criar fichas de N produtos". */
function SelectStep({ accountId }: { accountId: string }) {
  const navigate = useNavigate()
  const canEdit = useCan('marketplaces.edit')
  const [filters, setFilters] = useState<ListChannelListingBatchCandidatesParams>(NO_FILTERS)
  const [term, setTerm] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const [listingType, setListingType] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const query = useListChannelListingBatchCandidates(accountId, filters)
  const set = (patch: Partial<ListChannelListingBatchCandidatesParams>) => { setFilters((f) => ({ ...f, ...patch })); setSelected([]) }
  const clear = () => { setFilters(NO_FILTERS); setTerm(''); setSelected([]) }

  const create = async () => {
    setBusy(true)
    setError(null)
    try {
      const batch = await createChannelListingBatch(accountId, {
        productIds: selected, listingType: listingType || null,
        filters: { categoryId: filters.categoryId ?? null, brandId: filters.brandId ?? null, term: filters.term ?? null, withoutListing: filters.withoutListing ?? true, withStock: filters.withStock ?? false, withPhotos: filters.withPhotos ?? false },
      })
      void navigate({ to: '/app/canais/publicar-varios', search: { conta: accountId, lote: batch.id } as never })
    } catch (e) {
      setError(message(e))
    } finally {
      setBusy(false)
    }
  }

  const data = query.data
  return (
    <section aria-label="Escolher produtos" className="space-y-3">
      <form className="flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); set({ term: term.trim() || undefined }) }}>
        <label className="grid gap-1 text-sm">Buscar
          <input className={field} value={term} onChange={(e) => setTerm(e.target.value)} placeholder="Código ou nome" />
        </label>
        <label className="grid gap-1 text-sm">Categoria
          <select className={field} value={filters.categoryId ?? ''} onChange={(e) => set({ categoryId: e.target.value || undefined })}>
            <option value="">Todas</option>
            {data?.categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm">Marca
          <select className={field} value={filters.brandId ?? ''} onChange={(e) => set({ brandId: e.target.value || undefined })}>
            <option value="">Todas</option>
            {data?.brands.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
          </select>
        </label>
        <label className="flex min-h-11 items-center gap-2 text-sm"><input type="checkbox" checked={filters.withoutListing ?? true} onChange={(e) => set({ withoutListing: e.target.checked })} />Sem anúncio nesta conta</label>
        <label className="flex min-h-11 items-center gap-2 text-sm"><input type="checkbox" checked={filters.withStock ?? false} onChange={(e) => set({ withStock: e.target.checked })} />Com estoque publicado</label>
        <label className="flex min-h-11 items-center gap-2 text-sm"><input type="checkbox" checked={filters.withPhotos ?? false} onChange={(e) => set({ withPhotos: e.target.checked })} />Com fotos</label>
        <button type="submit" className={secondary}>Buscar</button>
      </form>

      {query.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-12" /><Skeleton className="h-12" /></div>
        : query.isError || !data ? <ErrorState title="Não foi possível carregar os produtos." message={BATCH_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
          : data.items.length === 0 ? <EmptyState title={EMPTY_SELECTION_TITLE} description="Tire algum filtro para ver mais produtos." action={<button type="button" className={primary} onClick={clear}>Limpar filtros</button>} />
            : (
              <>
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <p className="text-sm" aria-live="polite">
                    <b className="tabular-nums">{selected.length}</b> de <span className="tabular-nums">{data.total}</span> produtos marcados · até <span className="tabular-nums">{data.maxProducts}</span> por lote
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <button type="button" className={secondary} onClick={() => setSelected(selectAll(data.items, data.maxProducts))}>Marcar os que podem entrar</button>
                    {selected.length > 0 ? <button type="button" className={secondary} onClick={() => setSelected([])}>Desmarcar</button> : null}
                  </div>
                </div>
                <ul className="divide-y divide-border rounded-md border border-border bg-card">
                  {data.items.map((c) => (
                    <li key={c.productId} className="flex flex-wrap items-center gap-3 px-3 py-2">
                      <input type="checkbox" aria-label={`Marcar ${c.name}`} disabled={!!c.reason} checked={selected.includes(c.productId)}
                        onChange={() => setSelected((s) => (s.includes(c.productId) || s.length < data.maxProducts ? toggle(s, c.productId) : s))} />
                      <div className="min-w-0 flex-1">
                        <p className="font-semibold">{c.name}</p>
                        <p className="text-xs text-muted-foreground">
                          {c.code}{c.categoryName ? ` · ${c.categoryName}` : ''}{c.brandName ? ` · ${c.brandName}` : ''}{c.hasPhotos ? '' : ' · sem foto'}
                          {c.publishedStock != null ? <> · estoque <span className="tabular-nums">{c.publishedStock.toLocaleString('pt-BR')}</span></> : null}
                        </p>
                        {c.reason ? <p className="text-xs text-muted-foreground">{c.reason}</p> : null}
                      </div>
                    </li>
                  ))}
                </ul>
                {canEdit ? (
                  <div className="flex flex-wrap items-end gap-2">
                    <label className="grid gap-1 text-sm">Tipo de anúncio para todas
                      <select className={field} value={listingType} onChange={(e) => setListingType(e.target.value)}>
                        {LISTING_TYPES.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
                      </select>
                    </label>
                    <button type="button" className={primary} disabled={busy || selected.length === 0} onClick={() => void create()}>{createLabel(selected.length)}</button>
                  </div>
                ) : <p className="text-sm text-muted-foreground">Para criar as fichas é preciso a permissão Editar em Canais de venda.</p>}
                <p role="status" aria-live="polite" className="text-sm text-crit-ink">{error}</p>
              </>
            )}
    </section>
  )
}

/** Passos 2 a 4 (CA 2, 3, 5, 8 e 10): o andamento, a grade com as abas, publicar, o resultado e o histórico. */
function BatchView({ accountId, batchId }: { accountId: string; batchId: string }) {
  const query = useGetChannelListingBatch(accountId, batchId, {
    query: { refetchInterval: (q) => (q.state.data && (q.state.data.state === 'Creating' || q.state.data.rows.some((r) => r.tab === 'Sending')) ? 3000 : false) },
  })
  const batch = query.data
  if (query.isPending) return <><Steps step={1} /><div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-40" /></div></>
  if (query.isError || !batch) {
    return <><Steps step={1} /><ErrorState title="Não foi possível carregar o lote." message={BATCH_ERROR_MESSAGE} onRetry={() => void query.refetch()} /></>
  }
  return <BatchBody batch={batch} />
}

function BatchBody({ batch }: { batch: ListingBatchDto }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const [tab, setTab] = useState<string | null>(null)
  const [selected, setSelected] = useState<string[]>([])
  const [note, setNote] = useState<string | null>(null)
  const { accountId, id: batchId } = batch
  const refresh = () => client.invalidateQueries({ queryKey: getGetChannelListingBatchQueryKey(accountId, batchId) })
  const step = stepOf(batch)
  const rows = rowsOfTab(batch.rows, tab)
  const creating = batch.state === 'Creating'

  const resume = async () => {
    try { await resumeChannelListingBatch(accountId, batchId); setNote('Criação das fichas retomada.'); await refresh() } catch (e) { setNote(message(e)) }
  }
  const next = (label: string) => {
    if (label === NEXT_PUBLISHED) void navigate({ to: '/app/canais/anuncios', search: { conta: accountId } as never })
    else if (label === NEXT_FIX) setTab('Failed')
  }

  return (
    <div className="space-y-4">
      <Steps step={step} />
      <p className="text-sm text-muted-foreground">
        Lote de <span className="tabular-nums">{batch.total}</span> produtos{batch.createdBy ? `, criado por ${batch.createdBy}` : ''} em <span className="tabular-nums">{formatDateTime(batch.createdAt)}</span>
      </p>

      {creating ? (
        <section aria-label="Andamento" className="space-y-2 rounded-md border border-border bg-card p-3">
          <p role="status" aria-live="polite" className="font-semibold tabular-nums">{progressLabel(batch.processed, batch.total)}</p>
          <progress className="h-2 w-full" max={Math.max(batch.total, 1)} value={batch.processed} />
          {batch.stalled && batch.canEdit ? (
            <p className="flex flex-wrap items-center gap-2 text-sm">A criação parou.<button type="button" className={secondary} onClick={() => void resume()}>Retomar</button></p>
          ) : null}
        </section>
      ) : null}

      {batch.skipped.length > 0 ? (
        <details className="rounded-md border border-border bg-card p-3 text-sm">
          <summary className="cursor-pointer font-semibold"><span className="tabular-nums">{batch.skipped.length}</span> produtos ficaram fora</summary>
          <ul className="mt-2 space-y-1">{batch.skipped.map((s) => <li key={s.productId}>{s.code} · {s.name}: <span className="text-muted-foreground">{s.reason}</span></li>)}</ul>
        </details>
      ) : null}

      {step >= 2 ? <ResultSection batch={batch} onNext={next} onDone={refresh} /> : null}

      {batch.rows.length > 0 ? (
        <>
          <div role="tablist" aria-label="Filtrar fichas" className="flex flex-wrap gap-2">
            <button type="button" role="tab" aria-selected={tab === null} className={cn(secondary, tab === null && 'border-primary')} onClick={() => setTab(null)}>
              Todas <span className="ml-1 tabular-nums">{batch.rows.length}</span>
            </button>
            {batch.tabs.map((t) => (
              <button key={t.tab} type="button" role="tab" aria-selected={tab === t.tab} className={cn(secondary, tab === t.tab && 'border-primary')} onClick={() => setTab(t.tab)}>
                {t.label} <span className="ml-1 tabular-nums">{t.count}</span>
              </button>
            ))}
          </div>
          {batch.canEdit ? <BulkBar batch={batch} selected={selected} onDone={async (text) => { setNote(text); setSelected([]); await refresh() }} /> : null}
          <Grid batch={batch} rows={rows} selected={selected} onToggle={(id) => setSelected((s) => toggle(s, id))}
            onToggleAll={(on) => setSelected(on ? rows.map((r) => r.draftId) : [])} onNote={setNote} onDone={refresh} />
          {batch.canPublish ? <PublishPanel batch={batch} selected={selected} onDone={async (text) => { setNote(text); setSelected([]); await refresh() }} /> : null}
        </>
      ) : !creating ? <EmptyState title="Nenhuma ficha neste lote." description="Os produtos marcados já tinham ficha ou anúncio nesta conta." action={<Link to="/app/canais/publicar-varios" search={{ conta: accountId } as never} className={primary}>Escolher outros produtos</Link>} /> : null}

      <p role="status" aria-live="polite" className="text-sm">{note}</p>
      <History batch={batch} />
    </div>
  )
}

/** A grade (CA 3): tabela no computador e cartões a 400 px. */
function Grid({ batch, rows, selected, onToggle, onToggleAll, onNote, onDone }: {
  batch: ListingBatchDto; rows: ListingBatchRowDto[]; selected: string[]; onToggle: (id: string) => void; onToggleAll: (on: boolean) => void
  onNote: (text: string) => void; onDone: () => Promise<unknown>
}) {
  const all = rows.length > 0 && rows.every((r) => selected.includes(r.draftId))
  const retry = async (row: ListingBatchRowDto) => {
    try {
      await retryChannelListingDraft(batch.accountId, row.draftId, { version: row.version, code: null })
      onNote('Publicação de novo na fila.')
      await onDone()
    } catch (e) {
      onNote(twoFactorNeed(e) ? 'Esta publicação pede o código do autenticador: tente de novo pela ficha.' : message(e))
    }
  }
  if (rows.length === 0) return <EmptyState title="Nenhuma ficha nesta aba." />
  return (
    <div className="rounded-md border border-border bg-card">
      <div className="hidden grid-cols-[2rem_2fr_2fr_1fr_1fr_1fr_1.2fr] gap-2 border-b border-border px-3 py-2 text-xs font-semibold text-muted-foreground sm:grid">
        <input type="checkbox" aria-label="Marcar todas desta aba" checked={all} onChange={(e) => onToggleAll(e.target.checked)} />
        <span>Produto</span><span>Categoria</span><span>Pendências</span><span className="text-right">Preço</span><span className="text-right">{batch.canSeeCost ? 'Quanto sobra' : ''}</span><span>Situação</span>
      </div>
      <ul className="space-y-2 p-2 sm:space-y-0 sm:p-0">
        {rows.map((r) => (
          <li key={r.draftId} className="grid gap-2 rounded-md border border-border p-3 sm:grid-cols-[2rem_2fr_2fr_1fr_1fr_1fr_1.2fr] sm:items-center sm:rounded-none sm:border-0 sm:border-b sm:px-3 sm:py-2">
            <input type="checkbox" aria-label={`Marcar ${r.name}`} checked={selected.includes(r.draftId)} onChange={() => onToggle(r.draftId)} />
            <div className="min-w-0">
              <Link to="/app/canais/fichas/$id" params={{ id: r.draftId }} search={{ conta: batch.accountId } as never} className="font-semibold text-primary">{r.title || r.name}</Link>
              <p className="text-xs text-muted-foreground">{r.code}</p>
            </div>
            <div className="min-w-0 text-sm">
              <span>{r.categoryName ?? 'Categoria a escolher'}</span>
              {r.categoryChip ? (
                <span className="ml-1 inline-flex items-center">
                  <StatusChip tone={categoryChipTone(r.categoryChip)}>{r.categoryChip}</StatusChip>
                  <Dica nome={r.categoryChip} texto={r.categoryChip === 'Lembrada' ? BATCH_DICAS.lembrada : BATCH_DICAS.sugerida} />
                </span>
              ) : null}
            </div>
            <span className="text-sm">{issuesLabel(r.issues)}</span>
            <span className="text-sm tabular-nums sm:text-right">{r.price != null ? formatMoney(r.price) : 'Sem preço'}</span>
            <span className="text-sm tabular-nums sm:text-right">{batch.canSeeCost ? (leftoverLabel(r.leftoverPercent) ?? '—') : ''}</span>
            <div className="flex flex-wrap items-center gap-2">
              <StatusChip tone={draftStatusTone(r.status)}>{r.statusLabel}</StatusChip>
              {r.tab === 'Failed' ? (
                <>
                  <Link to="/app/canais/fichas/$id" params={{ id: r.draftId }} search={{ conta: batch.accountId } as never} className="text-sm font-semibold text-primary">Corrigir</Link>
                  {r.status === 'Failed' && batch.canPublish ? <button type="button" className="text-sm font-semibold text-primary" onClick={() => void retry(r)}>Tentar de novo</button> : null}
                </>
              ) : null}
            </div>
            {r.reason ? <p className="text-xs text-muted-foreground sm:col-span-7">{r.reason}</p> : null}
          </li>
        ))}
      </ul>
    </div>
  )
}

/** Edição comum (CA 3): aceitar as sugeridas, o tipo, a condição ou um atributo da mesma categoria, para as selecionadas. */
function BulkBar({ batch, selected, onDone }: { batch: ListingBatchDto; selected: string[]; onDone: (text: string) => Promise<unknown> }) {
  const [listingType, setListingType] = useState('')
  const [condition, setCondition] = useState('')
  const [busy, setBusy] = useState(false)
  const chosen = batch.rows.filter((r) => selected.includes(r.draftId))
  const suggested = chosen.filter((r) => r.categoryChip === 'Sugerida: confira')
  const categories = [...new Set(chosen.map((r) => r.categoryId))]
  const sameCategory = chosen.length > 0 && categories.length === 1 && categories[0] ? chosen[0] : null
  if (selected.length === 0) return <p className="text-sm text-muted-foreground">Marque fichas na grade para aceitar categorias, trocar o tipo, a condição ou um campo de uma vez.</p>

  const run = async (body: Parameters<typeof bulkEditChannelListingBatch>[2]) => {
    setBusy(true)
    try {
      const result = await bulkEditChannelListingBatch(batch.accountId, batch.id, body)
      const skipped = result.skipped.length > 0 ? `; ${result.skipped.length} ficaram fora (${result.skipped.map((s) => s.reason).join('; ')})` : ''
      await onDone(`${result.changed} ${result.changed === 1 ? 'ficha alterada' : 'fichas alteradas'}${skipped}.`)
    } catch (e) {
      await onDone(message(e))
    } finally {
      setBusy(false)
    }
  }
  const base = { draftIds: selected, acceptSuggested: false, listingType: null, condition: null, attribute: null }
  return (
    <section aria-label="Alterar as marcadas" className="flex flex-wrap items-end gap-2 rounded-md border border-border bg-card p-3">
      <p className="w-full text-sm"><b className="tabular-nums">{selected.length}</b> marcadas</p>
      {suggested.length > 0 ? (
        <button type="button" className={secondary} disabled={busy} onClick={() => void run({ ...base, draftIds: suggested.map((r) => r.draftId), acceptSuggested: true })}>
          Aceitar as categorias sugeridas (<span className="tabular-nums">{suggested.length}</span>)
        </button>
      ) : null}
      <label className="grid gap-1 text-sm">Tipo de anúncio
        <select className={field} value={listingType} onChange={(e) => setListingType(e.target.value)}>
          {LISTING_TYPES.filter((t) => t.value).map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
          <option value="">Escolher</option>
        </select>
      </label>
      <button type="button" className={secondary} disabled={busy || !listingType} onClick={() => void run({ ...base, listingType })}>Aplicar o tipo</button>
      <label className="grid gap-1 text-sm">Condição
        <select className={field} value={condition} onChange={(e) => setCondition(e.target.value)}>
          <option value="">Escolher</option>
          {CONDITIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
        </select>
      </label>
      <button type="button" className={secondary} disabled={busy || !condition} onClick={() => void run({ ...base, condition })}>Aplicar a condição</button>
      {sameCategory ? <BulkAttribute accountId={batch.accountId} draftId={sameCategory.draftId} busy={busy} onApply={(attribute) => void run({ ...base, attribute })} /> : null}
    </section>
  )
}

/** Um campo da ficha técnica para as marcadas, quando todas estão na mesma categoria (os campos vêm da primeira). */
function BulkAttribute({ accountId, draftId, busy, onApply }: {
  accountId: string; draftId: string; busy: boolean; onApply: (attribute: { attributeId: string; valueId: string | null; value: string | null; unit: string | null; clear: boolean }) => void
}) {
  const specs = useGetChannelListingDraftSpecs(accountId, draftId)
  const [attributeId, setAttributeId] = useState('')
  const [value, setValue] = useState('')
  const fields = (specs.data?.fields ?? []).filter((f) => !f.locked)
  const current = fields.find((f) => f.id === attributeId)
  if (fields.length === 0) return null
  const listed = !!current && current.values.length > 0
  return (
    <>
      <label className="grid gap-1 text-sm">Campo da ficha técnica
        <select className={field} value={attributeId} onChange={(e) => { setAttributeId(e.target.value); setValue('') }}>
          <option value="">Escolher</option>
          {fields.map((f) => <option key={f.id} value={f.id}>{f.name}</option>)}
        </select>
      </label>
      {current ? (
        <label className="grid gap-1 text-sm">Valor
          {listed ? (
            <select className={field} value={value} onChange={(e) => setValue(e.target.value)}>
              <option value="">Escolher</option>
              {current.values.map((v) => <option key={v.id} value={v.id}>{v.name}</option>)}
            </select>
          ) : <input className={field} value={value} onChange={(e) => setValue(e.target.value)} />}
        </label>
      ) : null}
      <button type="button" className={secondary} disabled={busy || !current || !value.trim()}
        onClick={() => onApply({ attributeId, valueId: listed ? value : null, value: listed ? null : value.trim(), unit: null, clear: false })}>Aplicar o campo</button>
    </>
  )
}

/** Publicar (CA 5 e 6): a prévia agrupada, os tetos e a confirmação com o efeito. Acima do limite de lote, o pedido fica retido para quem aprova. */
function PublishPanel({ batch, selected, onDone }: { batch: ListingBatchDto; selected: string[]; onDone: (text: string) => Promise<unknown> }) {
  const [preview, setPreview] = useState<ListingBatchPreviewDto | null>(null)
  const [open, setOpen] = useState(false)
  const [code, setCode] = useState('')
  const [error, setError] = useState<string | null>(null)
  const ready = batch.rows.filter((r) => r.tab === 'Ready')
  const chosen = selected.length > 0 ? ready.filter((r) => selected.includes(r.draftId)).map((r) => r.draftId) : ready.map((r) => r.draftId)
  const caps = batch.caps
  const held = !!preview && preview.buttonLabel.startsWith('Pedir')

  const check = async () => {
    setError(null)
    try { setPreview(await previewChannelListingBatch(batch.accountId, batch.id, { draftIds: chosen })) } catch (e) { setError(message(e)) }
  }
  const publish = async () => {
    if (!preview) return
    const result = await publishChannelListingBatch(batch.accountId, batch.id, { draftIds: chosen, previewVersion: preview.previewVersion, code: code || null })
    setPreview(null)
    setCode('')
    await onDone(result.message)
  }

  return (
    <section aria-label="Publicar" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <p className="inline-flex flex-wrap items-center gap-1">
        Teto por envio <b className="tabular-nums">{caps.perSendMax}</b> · Teto por dia <b className="tabular-nums">{caps.perDayMax}</b>
        <Dica nome="Teto por dia" texto={BATCH_DICAS.tetoPorDia} />
        · <span className="tabular-nums">{caps.sentInWindow}</span> enviados nas últimas 24 h · limite de lote <span className="tabular-nums">{caps.batchLimit}</span>
      </p>
      {chosen.length === 0 ? <p className="text-muted-foreground">Nenhuma ficha pronta {selected.length > 0 ? 'entre as marcadas' : 'neste lote'}: resolva as pendências na grade.</p> : preview ? (
        <div className="space-y-2">
          <p className="font-semibold">{preview.text}</p>
          {preview.notReady.length > 0 ? <p className="text-muted-foreground"><span className="tabular-nums">{preview.notReady.length}</span> deixaram de estar prontas e ficam fora.</p> : null}
          {held ? <p className="inline-flex items-center text-muted-foreground">Retido para conferência<Dica nome="Retido para conferência" texto={BATCH_DICAS.retido} /></p> : null}
          <div className="flex flex-wrap gap-2">
            <button type="button" className={primary} disabled={!held && preview.now === 0} onClick={() => setOpen(true)}>{preview.buttonLabel}</button>
            <button type="button" className={secondary} onClick={() => setPreview(null)}>Voltar</button>
          </div>
          <ConfirmDialog open={open} onOpenChange={setOpen} verb={held ? 'Pedir aprovação' : 'Publicar'} done={held ? 'Pedido de aprovação enviado' : 'Publicação na fila'}
            title={preview.buttonLabel} description={preview.effect} onConfirm={publish}>
            {preview.twoFactorRequired ? (
              <label className="grid gap-1 text-sm">Código do autenticador
                <input className={field} inputMode="numeric" autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} />
              </label>
            ) : null}
          </ConfirmDialog>
        </div>
      ) : (
        <button type="button" className={primary} onClick={() => void check()}>Conferir antes de publicar (<span className="tabular-nums">{chosen.length}</span>)</button>
      )}
      <p role="status" aria-live="polite" className="text-crit-ink">{error}</p>
    </section>
  )
}

/** Resultado (CA 8): a frase, o próximo passo e "Pausar os publicados deste lote". */
function ResultSection({ batch, onNext, onDone }: { batch: ListingBatchDto; onNext: (label: string) => void; onDone: () => Promise<unknown> }) {
  const [text, setText] = useState<string | null>(null)
  const result = batch.result
  return (
    <section aria-label="Resultado" className="space-y-2 rounded-md border border-border bg-card p-3">
      <p role="status" aria-live="polite" className="font-semibold">{result.text}</p>
      <div className="flex flex-wrap gap-2">
        {result.nextSteps.map((s) => <button key={s} type="button" className={secondary} onClick={() => onNext(s)}>{s}</button>)}
        {batch.canPublish && result.published > 0 ? (
          <ConfirmDialog verb="Pausar" done="Pedido de pausa enviado" title="Pausar os publicados deste lote?" description="Os anúncios ativos deste lote param de vender no canal. Dá para reativar depois."
            onConfirm={async () => { const r = await pauseChannelListingBatch(batch.accountId, batch.id); setText(r.message); await onDone() }}
            trigger={<button type="button" className={secondary}>Pausar os publicados deste lote</button>} />
        ) : null}
      </div>
      {text ? <p className="text-sm">{text}</p> : null}
    </section>
  )
}

/** Histórico (CA 10): cada envio com quem confirmou, a prévia vista, quem aprovou e quantos foram. */
function History({ batch }: { batch: ListingBatchDto }) {
  if (batch.sends.length === 0) return null
  return (
    <details className="rounded-md border border-border bg-card p-3 text-sm">
      <summary className="cursor-pointer font-semibold">Histórico do lote</summary>
      <ul className="mt-2 space-y-2">
        {batch.sends.map((s) => (
          <li key={s.id}>
            <p><StatusChip tone={s.state === 'Held' ? 'warn' : s.state === 'Refused' || s.state === 'Expired' ? 'neutral' : 'ok'}>{sendStateLabel(s.state)}</StatusChip>{' '}
              <span className="tabular-nums">{s.count}</span> fichas, <span className="tabular-nums">{s.sent}</span> enviadas</p>
            <p className="text-xs text-muted-foreground">{s.preview}</p>
            <p className="text-xs text-muted-foreground">
              Pedido por {s.requestedBy ?? 'alguém'} em <span className="tabular-nums">{formatDateTime(s.requestedAt)}</span>
              {s.decidedAt ? <> · decidido por {s.decidedBy ?? 'alguém'} em <span className="tabular-nums">{formatDateTime(s.decidedAt)}</span></> : null}
            </p>
          </li>
        ))}
      </ul>
    </details>
  )
}
