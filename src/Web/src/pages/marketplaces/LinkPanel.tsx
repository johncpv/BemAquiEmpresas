import { useState } from 'react'
import { changeChannelListingLink, linkChannelListing, unlinkChannelListing, useSearchChannelLinkProducts } from '@/api/generated/bemaqui'
import type { LinkKitComponent, LinkProductOption, ListingDto, ListingLinkDto, ListingVariationDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { CopyCodeAction } from './CopyCodeAction'
import { CHANNEL_FULFILLMENT, CHECK_LINK, LINK_DICAS, LISTING_CHANGED_KIND, unitsError } from './links'
import { variationLabel } from './listings'

const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

export interface LinkTarget { listing: ListingDto; variation?: ListingVariationDto | null }

export type Picked = Pick<LinkProductOption, 'productId' | 'code' | 'name' | 'isKit' | 'kitComponents'> & { linkedListings?: number }

const fromLink = (link: ListingLinkDto): Picked => ({ productId: link.productId, code: link.productCode, name: link.productName, isKit: link.isKit, kitComponents: link.kitComponents })

/**
 * "Vincular" e "Trocar vínculo" (MKT-00e2 CA 10 a 13): busca o produto por código, nome ou código de barras, a quantidade por unidade vendida (inteira, de 1 ao
 * teto) e confirma. Kit mostra os componentes que a venda vai baixar; anúncio do centro do canal avisa que nunca recebe estoque. "Desvincular" pede confirmação.
 * Tudo é conferido de novo no servidor; a versão lida vai junto para a troca e o desvínculo (409 se outra pessoa mudou antes).
 */
export function LinkPanel({ accountId, target, channelName, onOpenChange, onDone }: {
  accountId: string
  target: LinkTarget | null
  channelName: string
  onOpenChange: (open: boolean) => void
  onDone: (message: string) => void
}) {
  const existing = target ? (target.variation ? target.variation.link : target.listing.link) ?? null : null
  const changed = existing?.issueKind === LISTING_CHANGED_KIND
  return (
    <SidePanel open={!!target} onOpenChange={onOpenChange} title={changed ? CHECK_LINK : existing ? 'Trocar vínculo' : 'Vincular'}
      description={target ? `${target.listing.title}${target.variation ? ` · ${variationLabel(target.variation)}` : ''}` : undefined} initialFocus="first-field">
      {target && existing && changed ? <ChangedLink accountId={accountId} existing={existing} onDone={onDone} /> : null}
      {target && !changed ? <LinkForm key={`${target.listing.id}:${target.variation?.id ?? ''}`} accountId={accountId} target={target} existing={existing} channelName={channelName} onDone={onDone} /> : null}
    </SidePanel>
  )
}

/**
 * "Conferir vínculo" (MKT-01c CA 9 e 11): o anúncio mudou no canal e o vínculo não bate mais. O vínculo antigo nunca é reaproveitado: a única ação é desvincular
 * (com confirmação); depois, a linha certa aparece em Sem vínculo ou em Sugestão de vínculo.
 */
function ChangedLink({ accountId, existing, onDone }: { accountId: string; existing: ListingLinkDto; onDone: (message: string) => void }) {
  return (
    <div className="space-y-4" data-panel-body>
      <p className="text-sm"><StatusChip tone="crit">{existing.issue}</StatusChip></p>
      <p className="text-sm">Vinculado a <b className="tabular-nums">{existing.productCode}</b> · {existing.productName}.</p>
      <p className="text-sm text-muted-foreground">{LINK_DICAS.mudou}</p>
      <ConfirmDialog verb="Desvincular" done="Desvinculado" title="Desvincular este anúncio?"
        description="O vínculo antigo sai e a mudança fica na auditoria. Depois, vincule a linha certa."
        onConfirm={async () => { await unlinkChannelListing(accountId, existing.id, { version: existing.version }); onDone('Anúncio desvinculado') }}
        trigger={<button type="button" className={primary}>Desvincular</button>} />
    </div>
  )
}

function LinkForm({ accountId, target, existing, channelName, onDone }: { accountId: string; target: LinkTarget; existing: ListingLinkDto | null; channelName: string; onDone: (message: string) => void }) {
  const [term, setTerm] = useState('')
  const [search, setSearch] = useState('')
  const [picked, setPicked] = useState<Picked | null>(existing ? fromLink(existing) : null)
  const [units, setUnits] = useState(existing ? String(existing.unitsPerSale) : '1')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const products = useSearchChannelLinkProducts({ q: search }, { query: { enabled: search.length >= 2 } })
  const unitsProblem = unitsError(units)

  const save = async () => {
    if (!picked || unitsProblem) return
    setSaving(true)
    setError(null)
    try {
      if (existing) {
        await changeChannelListingLink(accountId, existing.id, { productId: picked.productId, unitsPerSale: units.trim(), version: existing.version })
        notifySuccess('Vínculo trocado')
        onDone('Vínculo trocado')
      } else {
        await linkChannelListing(accountId, { listingId: target.listing.id, variationId: target.variation?.id ?? null, productId: picked.productId, unitsPerSale: units.trim() })
        notifySuccess('Anúncio vinculado')
        onDone('Anúncio vinculado')
      }
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar o vínculo. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className="space-y-4" data-panel-body>
      {target.listing.fulfillment === 'Channel' ? <p className="text-sm"><StatusChip tone="info">{CHANNEL_FULFILLMENT}</StatusChip><Dica nome={CHANNEL_FULFILLMENT} texto={LINK_DICAS.canal} /></p> : null}
      <p className="text-sm text-muted-foreground">SKU do anúncio: <b>{(target.variation ? target.variation.sellerSku : target.listing.sellerSku) ?? '—'}</b></p>
      <form role="search" className="space-y-2" onSubmit={(e) => { e.preventDefault(); setSearch(term.trim()) }}>
        <label className="flex flex-col gap-1 text-sm font-semibold">
          Produto (código, nome ou código de barras)
          <input type="search" value={term} maxLength={80} onChange={(e) => setTerm(e.target.value)} className={input} />
        </label>
        <button type="submit" className={secondary} disabled={term.trim().length < 2}>Buscar produto</button>
      </form>
      {search.length >= 2 ? <ProductResults query={products} pickedId={picked?.productId} onPick={setPicked} /> : null}
      {picked ? (
        <div className="space-y-2 rounded-md border border-border bg-card p-3">
          <p className="text-sm"><b className="tabular-nums">{picked.code}</b> · {picked.name}{picked.isKit ? <StatusChip tone="info" className="ml-2">Kit</StatusChip> : null}</p>
          {picked.isKit ? <KitComponents components={picked.kitComponents} /> : null}
          {picked.linkedListings === 0 ? <CopyCodeAction code={picked.code} channelName={channelName} /> : null}
        </div>
      ) : null}
      <div className="flex flex-col gap-1 text-sm font-semibold">
        <span className="inline-flex items-center"><label htmlFor="link-units">Quantidade por unidade vendida</label><Dica nome="Quantidade por unidade vendida" texto={LINK_DICAS.quantidade} /></span>
        <input id="link-units" inputMode="numeric" value={units} maxLength={9} onChange={(e) => setUnits(e.target.value)} aria-invalid={!!unitsProblem} aria-describedby="link-units-error" className={input} />
        <span id="link-units-error" className="text-xs font-normal text-crit-ink">{unitsProblem ?? ''}</span>
      </div>
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      <div className="flex flex-wrap gap-2">
        <button type="button" className={primary} disabled={!picked || !!unitsProblem || saving} onClick={() => void save()}>{existing ? 'Trocar vínculo' : 'Vincular'}</button>
        {existing ? (
          <ConfirmDialog verb="Desvincular" done="Desvinculado" title="Desvincular este anúncio?"
            description="O anúncio volta para Sem vínculo. A mudança fica na auditoria."
            onConfirm={async () => { await unlinkChannelListing(accountId, existing.id, { version: existing.version }); onDone('Anúncio desvinculado') }}
            trigger={<button type="button" className={secondary}>Desvincular</button>} />
        ) : null}
      </div>
    </div>
  )
}

export function ProductResults({ query, pickedId, onPick }: { query: { isPending: boolean; isError: boolean; data?: LinkProductOption[] }; pickedId?: string; onPick: (p: Picked) => void }) {
  if (query.isPending) return <p className="text-sm text-muted-foreground" aria-busy="true">Buscando produtos…</p>
  if (query.isError || !query.data) return <p role="alert" className="text-sm text-crit-ink">Não foi possível buscar os produtos. Tente de novo.</p>
  if (query.data.length === 0) return <p className="text-sm text-muted-foreground">Nenhum produto ativo com esse código, nome ou código de barras.</p>
  return (
    <ul aria-label="Produtos encontrados" className="max-h-64 space-y-1 overflow-y-auto">
      {query.data.map((p) => (
        <li key={p.productId}>
          <button type="button" aria-pressed={p.productId === pickedId} onClick={() => onPick(p)}
            className="flex min-h-11 w-full flex-wrap items-center gap-2 rounded-md border border-border px-3 py-2 text-left text-sm aria-pressed:border-primary aria-pressed:bg-muted">
            <b className="tabular-nums">{p.code}</b><span>{p.name}</span>
            {p.isKit ? <StatusChip tone="info">Kit</StatusChip> : null}
            {p.linkedListings > 0 ? <span className="text-xs text-muted-foreground">já em {p.linkedListings} {p.linkedListings === 1 ? 'anúncio' : 'anúncios'}</span> : null}
          </button>
        </li>
      ))}
    </ul>
  )
}

/** Componentes do kit e quanto de cada um a venda de uma unidade vai baixar (CA 12). */
export function KitComponents({ components }: { components: LinkKitComponent[] }) {
  const qty = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 })
  return (
    <div className="text-sm">
      <p className="text-xs text-muted-foreground">Cada venda baixa:</p>
      <ul className="list-disc pl-5">
        {components.map((c) => <li key={c.code}><span className="tabular-nums">{qty.format(c.quantity)}</span> × <b className="tabular-nums">{c.code}</b> {c.name}</li>)}
      </ul>
    </div>
  )
}
