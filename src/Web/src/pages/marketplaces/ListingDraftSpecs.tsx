import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  checkChannelListingDraft, getGetChannelListingDraftQueryKey, getGetChannelListingDraftSpecsQueryKey, getListChannelListingDraftsQueryKey,
  saveChannelListingDraftAttributes, setChannelListingDraftCategory, useGetChannelListingDraftSpecs, useListChannelCategories, useSearchChannelCategories,
} from '@/api/generated/bemaqui'
import type { ChannelCategoryNodeDto, ListingDraftSpecsDto, SpecFieldDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { DRAFT_DICAS, requiredLabel, SPECS_ERROR_MESSAGE, specOriginTone } from './drafts'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-60'
const linkButton = 'inline-flex min-h-11 items-center text-sm font-semibold text-primary'

type Props = { accountId: string; draftId: string; editable: boolean }

/** A leitura da ficha técnica: enquanto há leitura do canal na fila (sugestões, tipos, conferência), confere de novo a cada 5 s. */
export function useDraftSpecs(accountId: string, draftId: string) {
  return useGetChannelListingDraftSpecs(accountId, draftId, {
    query: {
      refetchInterval: (q) => {
        const d = q.state.data as ListingDraftSpecsDto | undefined
        return d && (d.suggestionsPending || d.listingTypesPending || d.checkPending) ? 5000 : false
      },
    },
  })
}

function useRefresh(accountId: string, draftId: string) {
  const client = useQueryClient()
  return async () => {
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftSpecsQueryKey(accountId, draftId) })
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftQueryKey(accountId, draftId) })
    await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(accountId) })
  }
}

/**
 * Seção "Categoria e ficha técnica" (MKT-06b CA 4 a 10 e 16): a categoria escolhida, as sugestões (do canal e "Usada da última vez"), a árvore e a busca do cache
 * da plataforma, e a ficha técnica com os obrigatórios primeiro, o contador e o chip de origem de cada valor. Texto do canal é sempre texto.
 */
export function DraftCategorySection({ accountId, draftId, editable }: Props) {
  const query = useDraftSpecs(accountId, draftId)
  const refresh = useRefresh(accountId, draftId)
  const [browsing, setBrowsing] = useState(false)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-8 w-1/2" /><Skeleton className="h-24" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar a ficha técnica" message={SPECS_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
  const specs = query.data
  if (!specs.usesCategories) return <p className="text-sm text-muted-foreground">Este canal não usa categoria nem ficha técnica.</p>

  const choose = async (categoryId: string, confirmDrop = false): Promise<void> => {
    try {
      await setChannelListingDraftCategory(accountId, draftId, { categoryId, version: specs.version, confirmDrop })
      notifySuccess('Categoria escolhida')
      setBrowsing(false)
      await refresh()
    } catch (e) {
      if (e instanceof ApiError && e.code === 'category_drops_values' && !confirmDrop) {
        if (window.confirm(e.message)) await choose(categoryId, true)
        return
      }
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível escolher a categoria. Tente de novo.')
    }
  }

  return (
    <div className="space-y-4">
      <div id="ficha-category" tabIndex={-1} className="space-y-2">
        {specs.category ? (
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <span>Categoria: <span className="font-semibold">{specs.category.path}</span></span>
            {specs.category.state !== 'Active' ? <StatusChip tone="crit">{specs.category.stateLabel}</StatusChip> : null}
            {specs.category.updatedAt ? <span className="text-muted-foreground">Dados do canal de <span className="tabular-nums">{formatDateTime(specs.category.updatedAt)}</span></span> : null}
            {specs.catalogOnlyUrl ? <a href={specs.catalogOnlyUrl} target="_blank" rel="noopener noreferrer" className={linkButton}>Publicar pelo {specs.channelName}</a> : null}
          </div>
        ) : <p className="text-sm">Nenhuma categoria escolhida.</p>}

        {editable && (specs.suggestions.length > 0 || specs.suggestionsPending) ? (
          <div className="space-y-1">
            <p className="text-sm font-semibold">Sugestões</p>
            {specs.suggestionsPending && specs.suggestions.length === 0 ? <p className="text-sm text-muted-foreground" aria-live="polite">Buscando sugestões do canal…</p> : null}
            <ul className="space-y-1">
              {specs.suggestions.map((s) => (
                <li key={`${s.source}-${s.id}`} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-2 text-sm">
                  <span><span className="font-semibold">{s.path ?? s.name}</span> <span className="text-muted-foreground">· {s.label}</span></span>
                  <button type="button" className={secondary} disabled={!s.choosable || s.id === specs.category?.id} onClick={() => void choose(s.id)}>Escolher</button>
                </li>
              ))}
            </ul>
          </div>
        ) : null}
        {editable ? <button type="button" className={linkButton} onClick={() => setBrowsing(!browsing)}>{browsing ? 'Fechar a árvore' : 'Procurar na árvore'}</button> : null}
        {browsing ? <CategoryBrowser accountId={accountId} onChoose={(id) => void choose(id)} /> : null}
      </div>

      <SpecSheet specs={specs} accountId={accountId} draftId={draftId} editable={editable} onSaved={refresh} />
    </div>
  )
}

/** Árvore e busca das categorias do canal (cache da plataforma, só leitura). "Chegando do canal" enquanto o ramo não foi lido. */
function CategoryBrowser({ accountId, onChoose }: { accountId: string; onChoose: (id: string) => void }) {
  const [trail, setTrail] = useState<ChannelCategoryNodeDto[]>([])
  const [text, setText] = useState('')
  const parent = trail.at(-1)?.id
  const tree = useListChannelCategories(accountId, parent ? { parent } : undefined, {
    query: { refetchInterval: (q) => ((q.state.data as { loading?: boolean } | undefined)?.loading ? 5000 : false) },
  })
  const search = useSearchChannelCategories(accountId, { q: text.trim() }, { query: { enabled: text.trim().length >= 3 } })
  const searching = text.trim().length >= 3
  const nodes = searching ? search.data?.nodes : tree.data?.nodes
  const pending = searching ? search.isPending : tree.isPending
  const failed = searching ? search.isError : tree.isError

  return (
    <div className="space-y-2 rounded-md border border-border p-3">
      <label htmlFor="ficha-category-search" className="flex flex-col gap-1 text-sm font-semibold">
        Buscar categoria
        <input id="ficha-category-search" className={input} value={text} maxLength={80} placeholder="Ex.: furadeira" onChange={(e) => setText(e.target.value)} />
      </label>
      {!searching && trail.length > 0 ? (
        <nav aria-label="Caminho na árvore" className="flex flex-wrap items-center gap-1 text-sm">
          <button type="button" className={linkButton} onClick={() => setTrail([])}>Início</button>
          {trail.map((n, i) => <button key={n.id} type="button" className={linkButton} onClick={() => setTrail(trail.slice(0, i + 1))}>› {n.name}</button>)}
        </nav>
      ) : null}
      {pending ? <Skeleton className="h-20" /> : failed ? <ErrorState title="Não foi possível ler as categorias" message={SPECS_ERROR_MESSAGE} onRetry={() => void (searching ? search.refetch() : tree.refetch())} />
        : !nodes || nodes.length === 0 ? (
          <p className="text-sm text-muted-foreground" aria-live="polite">{!searching && tree.data?.loading ? 'As categorias estão chegando do canal. Confira de novo em alguns minutos.' : 'Nenhuma categoria encontrada.'}</p>
        ) : (
          <ul className="space-y-1">
            {nodes.map((n) => (
              <li key={n.id} className="flex flex-wrap items-center justify-between gap-2 text-sm">
                <span>{searching ? n.path : n.name}{n.catalogOnly ? <span className="text-muted-foreground"> · só catálogo</span> : null}</span>
                {n.isLeaf
                  ? <button type="button" className={secondary} disabled={!n.choosable} onClick={() => onChoose(n.id)}>Escolher</button>
                  : <button type="button" className={linkButton} onClick={() => { setText(''); setTrail([...trail, n]) }}>Abrir</button>}
              </li>
            ))}
          </ul>
        )}
    </div>
  )
}

type Edit = { valueId: string | null; value: string; unit: string | null; clear: boolean }

/** A ficha técnica (CA 7, 8 e 16): obrigatórios primeiro, contador, chip de origem, campo travado quando o canal infere, e o salvar só dos campos mudados. */
function SpecSheet({ specs, accountId, draftId, editable, onSaved }: { specs: ListingDraftSpecsDto; accountId: string; draftId: string; editable: boolean; onSaved: () => Promise<void> }) {
  const [edits, setEdits] = useState<Record<string, Edit>>({})
  const [saving, setSaving] = useState(false)
  if (!specs.category) return <EmptyState title="Escolha a categoria para ver a ficha técnica." description="As sugestões acima vêm do título do anúncio." />
  if (!specs.category.loaded) return <p className="text-sm text-muted-foreground" aria-live="polite">Os dados da categoria estão chegando do canal. Confira de novo em alguns minutos.</p>
  if (specs.fields.length === 0) return <p className="text-sm text-muted-foreground">Esta categoria não pede ficha técnica.</p>

  const current = (f: SpecFieldDto): Edit => edits[f.id] ?? { valueId: f.valueId ?? null, value: f.value ?? '', unit: f.unit ?? null, clear: false }
  const change = (f: SpecFieldDto, patch: Partial<Edit>) => setEdits((e) => ({ ...e, [f.id]: { ...current(f), ...patch, clear: false } }))
  const save = async () => {
    setSaving(true)
    try {
      await saveChannelListingDraftAttributes(accountId, draftId, {
        values: Object.entries(edits).map(([attributeId, v]) => ({ attributeId, valueId: v.valueId, value: v.value === '' ? null : v.value, unit: v.unit, clear: v.clear })),
        version: specs.version,
      })
      notifySuccess('Ficha técnica salva')
      setEdits({})
      await onSaved()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível salvar a ficha técnica. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <div id="ficha-attributes" tabIndex={-1} className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <h3 className="inline-flex items-center text-sm font-semibold">Ficha técnica<Dica nome="Ficha técnica" texto={DRAFT_DICAS.fichaTecnica} /></h3>
        <StatusChip tone={specs.requiredFilled >= specs.requiredCount ? 'ok' : 'warn'}><span className="tabular-nums">{requiredLabel(specs.requiredFilled, specs.requiredCount)}</span></StatusChip>
      </div>
      <div className="grid gap-3 [grid-template-columns:repeat(auto-fill,minmax(min(100%,400px),1fr))]">
        {specs.fields.map((f) => {
          const v = current(f)
          const id = `ficha-attr-${f.id}`
          const disabled = !editable || f.locked
          return (
            <div key={f.id} className="flex flex-col gap-1 text-sm">
              <label htmlFor={id} className="flex flex-wrap items-center gap-2 font-semibold">
                {f.name}
                {f.required ? <span className="inline-flex items-center text-xs font-normal text-warn-ink">Obrigatório para o canal<Dica nome="Obrigatório para o canal" texto={DRAFT_DICAS.obrigatorio} /></span> : null}
                {f.originLabel && !edits[f.id] ? <StatusChip tone={specOriginTone(f.origin)}>{f.originLabel}</StatusChip> : null}
              </label>
              {f.locked ? <p className="text-muted-foreground">Preenchido pelo canal.</p>
                : f.type === 'List' || f.type === 'Boolean' ? (
                  <select id={id} className={input} disabled={disabled} value={f.type === 'Boolean' ? v.value : (v.valueId ?? '')}
                    onChange={(e) => change(f, f.type === 'Boolean' ? { value: e.target.value } : { valueId: e.target.value || null })}>
                    <option value="">Escolher</option>
                    {f.type === 'Boolean'
                      ? [<option key="true" value="true">Sim</option>, <option key="false" value="false">Não</option>]
                      : f.values.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
                  </select>
                ) : (
                  <div className="flex gap-2">
                    <input id={id} className={`${input} ${f.type === 'Text' ? '' : 'tabular-nums'}`} disabled={disabled} value={v.value} maxLength={f.maxLength ?? 255}
                      inputMode={f.type === 'Text' ? undefined : 'decimal'} onChange={(e) => change(f, { value: e.target.value, valueId: null })} />
                    {f.type === 'NumberUnit' ? (
                      <select aria-label={`Unidade de ${f.name}`} className={`${input} w-28`} disabled={disabled} value={v.unit ?? ''} onChange={(e) => change(f, { unit: e.target.value || null })}>
                        <option value="">Unidade</option>
                        {f.units.map((u) => <option key={u} value={u}>{u}</option>)}
                      </select>
                    ) : null}
                  </div>
                )}
              {f.problem ? <span role="alert" className="text-xs font-normal text-crit-ink">{f.problem}</span> : null}
              {editable && f.origin === 'Typed' && f.fromProduct && !edits[f.id]
                ? <button type="button" className={linkButton} onClick={() => setEdits((e) => ({ ...e, [f.id]: { valueId: null, value: '', unit: null, clear: true } }))}>Voltar ao do produto</button> : null}
            </div>
          )
        })}
      </div>
      {editable ? <button type="button" className={primary} disabled={saving || Object.keys(edits).length === 0} onClick={() => void save()}>{saving ? 'Salvando…' : 'Salvar ficha técnica'}</button> : null}
    </div>
  )
}

/**
 * Parte da seção "Tipo de anúncio e condições" que vem do canal (MKT-06b CA 11, 12 e 15): limites da categoria, avisos da conferência e "Conferir com o canal".
 * O tipo de anúncio em si fica no formulário da ficha, com as opções lidas do canal para esta conta.
 */
export function DraftChannelCheck({ accountId, draftId, editable }: Props) {
  const query = useDraftSpecs(accountId, draftId)
  const refresh = useRefresh(accountId, draftId)
  const [checking, setChecking] = useState(false)
  if (query.isPending) return <Skeleton className="h-10" />
  if (query.isError || !query.data) return <ErrorState title="Não foi possível ler o canal" message={SPECS_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
  const specs = query.data
  if (!specs.usesCategories) return null

  const check = async () => {
    setChecking(true)
    try {
      await checkChannelListingDraft(accountId, draftId, { version: specs.version })
      notifySuccess('Conferência pedida ao canal')
      await refresh()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : SPECS_ERROR_MESSAGE)
    } finally {
      setChecking(false)
    }
  }

  return (
    <div className="space-y-2 text-sm">
      {specs.listingTypesPending ? <p className="text-muted-foreground" aria-live="polite">Lendo os tipos de anúncio da conta no canal…</p> : null}
      {specs.manufacturingDaysMax ? <p className="text-muted-foreground">O canal aceita prazo de fabricação de até <span className="tabular-nums">{specs.manufacturingDaysMax}</span> dias.</p> : null}
      {specs.refurbishedMinWarrantyDays ? <p className="text-muted-foreground">Recondicionado exige garantia de <span className="tabular-nums">{specs.refurbishedMinWarrantyDays}</span> dias ou mais.</p> : null}
      {specs.warnings.length > 0 ? (
        <ul className="space-y-1" aria-label="Avisos do canal">
          {specs.warnings.map((w, i) => <li key={`${w.attributeId ?? ''}-${i}`} className="flex items-center gap-2"><StatusChip tone="warn">Atenção</StatusChip>{w.message}</li>)}
        </ul>
      ) : null}
      <div className="flex flex-wrap items-center gap-2">
        {editable && specs.canCheckWithChannel
          ? <button type="button" className={secondary} disabled={checking || specs.checkPending} onClick={() => void check()}>{specs.checkPending ? 'Conferindo no canal…' : 'Conferir com o canal'}</button> : null}
        {specs.checkedAt ? <span className="text-muted-foreground">Conferida em <span className="tabular-nums">{formatDateTime(specs.checkedAt)}</span></span> : null}
      </div>
    </div>
  )
}
