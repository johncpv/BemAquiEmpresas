import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { type ReactNode, useEffect, useState } from 'react'
import {
  approveChannelHeldPrices, discardChannelHeldPrices, getGetChannelAccountPriceQueryKey, getGetChannelAccountQueryKey, getListChannelHeldPricesQueryKey, resendChannelLinkPrice,
  setChannelAccountPriceList, setChannelPriceBreaker, setChannelPublishPrice, useGetChannelAccountPrice, useGetChannelListingPublishedPrice, useGetChannelPricePreview,
  useListChannelHeldPrices,
} from '@/api/generated/bemaqui'
import type { AccountPriceDto, ChannelAccountDetail, HeldDecisionItem, HeldPriceDto, PricePreviewDto, PublishedPriceChipDto, PublishedPriceLineDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { safeChannelUrl } from './listings'
import { STOCK_ORIGIN } from './origin'
import { DROP_LIMIT_MAX, heldKindLabel, heldPeakNote, heldPhrase, money, parseDropLimit, PRICE, PRICE_DICAS, previewPeakNote, priceActions, priceLook, signedPercent } from './price'
import { heldItem, SEND, STOCK, SWITCH_LINES } from './stock'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const secondary = 'inline-flex min-h-11 items-center justify-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const PAGE_SIZE = 20

const problemText = (e: unknown, fallback: string) => (e instanceof ApiError && e.code === 'concurrency_conflict'
  ? 'Outra pessoa alterou esta conta. Recarregue a página e refaça a mudança.'
  : e instanceof ApiError ? e.message : fallback)

/** Chip da situação do preço publicado: texto e ícone, nunca só cor. */
/** Selo "Promoção": o alvo veio de uma promoção (revisão B2). */
function PromotionSeal() {
  return <span className="ml-2 inline-flex rounded-sm border border-border bg-muted px-1.5 py-0.5 text-xs font-semibold text-foreground">{PRICE.promotion}</span>
}

export function PriceChip({ state }: { state: string }) {
  const { tone, label, Icon } = priceLook(state)
  return <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
}

/** Coluna "Preço" da lista de anúncios (CA 21): o publicado (ou o que seria) e o chip. Sem custo nem margem. */
export function PriceCell({ chip }: { chip: PublishedPriceChipDto | null | undefined }) {
  if (!chip || chip.state === 'Unlinked') return <span className="text-muted-foreground">—</span>
  const shown = chip.state === 'InSync' ? chip.published : (chip.target ?? chip.published)
  return (
    <span className="inline-flex flex-col gap-1 md:items-end">
      <span className="font-semibold tabular-nums">{money(shown)}</span>
      <PriceChip state={chip.state} />
    </span>
  )
}

/**
 * Bloco "Preço publicado" do detalhe do anúncio (CA 21): **Publicado**, **Tabela da conta** e **Mínimo** lado a lado (a 400 px, empilhados), o chip, a frase do caso,
 * "Reenviar preço" e os atalhos para a tabela e o mínimo. Estados de carregando, vazio (sem tabela, com "Criar tabela desta conta") e erro.
 */
export function PublishedPriceBlock({ accountId, listingId, channelUrl, channelName }: { accountId: string; listingId: string; channelUrl?: string | null; channelName?: string }) {
  const query = useGetChannelListingPublishedPrice(accountId, listingId)
  const title = <h2 className="font-semibold">{PRICE.block}</h2>
  if (query.isPending) return <section aria-busy="true" className="space-y-2">{title}<Skeleton className="h-6 w-2/3" /><Skeleton className="h-16" /></section>
  if (query.isError || !query.data) {
    return <section className="space-y-2">{title}<ErrorState title={PRICE.error} message="Confira a conexão e tente de novo." onRetry={() => void query.refetch()} /></section>
  }
  const lines = query.data
  if (lines.length === 0 || lines.every((l) => l.state === 'Unlinked')) {
    return <section className="space-y-2">{title}<EmptyState title="Vincule o anúncio para publicar o preço" /></section>
  }
  if (lines.every((l) => !l.priceListName && l.state === 'Off')) {
    return (
      <section className="space-y-2">
        {title}
        <EmptyState title={PRICE.noPriceList} action={<Link to="/app/catalogo/tabelas-de-preco" className={primary}>{PRICE.createList}</Link>} />
      </section>
    )
  }
  return (
    <section className="space-y-3">
      {title}
      <ul className="space-y-3">
        {lines.map((line) => <PriceLine key={`${line.listingId}-${line.variationId ?? ''}`} line={line} accountId={accountId} channelUrl={channelUrl} channelName={channelName} onChanged={() => void query.refetch()} />)}
      </ul>
    </section>
  )
}

function PriceLine({ line, accountId, onChanged, channelUrl, channelName }: { line: PublishedPriceLineDto; accountId: string; onChanged: () => void; channelUrl?: string | null; channelName?: string }) {
  const canEdit = useCan('marketplaces.edit')
  const canPricing = useCan('pricing.edit')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const actions = priceActions(line.state)
  const resend = async () => {
    if (!line.linkId) return
    setBusy(true)
    setError(undefined)
    try {
      await resendChannelLinkPrice(accountId, line.linkId)
      notifySuccess(PRICE.resent)
      onChanged()
    } catch (e) {
      setError(problemText(e, 'Não foi possível reenviar. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  const name = line.variation ?? (line.productName ? `${line.productCode ?? ''} ${line.productName}`.trim() : 'Anúncio')
  const off = line.state === 'Off'
  return (
    <li className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-semibold">{name}</span>
        <PriceChip state={line.state} />
      </div>
      <dl className="grid grid-cols-1 gap-2 sm:grid-cols-3">
        <div>
          <dt className="text-xs text-muted-foreground">{PRICE.published}</dt>
          <dd className="font-semibold tabular-nums">{money(line.published ?? line.channelPrice)}</dd>
        </div>
        <div>
          <dt className="text-xs text-muted-foreground">{off ? PRICE.wouldPublish : PRICE.target}</dt>
          <dd className="font-semibold tabular-nums">{money(line.target)}{line.unitsPerSale > 1 ? <span className="ml-1 text-xs font-normal text-muted-foreground">({line.unitsPerSale} por venda)</span> : null}</dd>
          {line.priceListName ? <dd className="text-xs text-muted-foreground">{line.priceListName}</dd> : null}
        </div>
        <div>
          <dt className="inline-flex items-center text-xs text-muted-foreground">{PRICE.minimum}<Dica nome={PRICE.minimum} texto={PRICE_DICAS.minimo} /></dt>
          <dd className="font-semibold tabular-nums">{money(line.minimum)}</dd>
        </div>
      </dl>
      {line.message ? <p className="text-xs">{line.message}</p> : null}
      {line.state === 'Held' ? <p className="inline-flex items-center text-xs font-semibold">{SEND.heldChip}{line.heldCause ? ` · ${line.heldCause}` : ''}<Dica nome="Retido" texto={PRICE_DICAS.retido} /></p> : null}
      {line.state === 'Rejected' ? <p className="inline-flex items-center text-xs font-semibold">Recusado pelo canal<Dica nome="Recusado pelo canal" texto={PRICE_DICAS.recusado} /></p> : null}
      {line.state === 'Pending' && !line.exercised ? <p className="text-xs text-muted-foreground">A conta está pausada ou sem acesso: nada é enviado até ela voltar.</p> : null}
      {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
      <div className="flex flex-wrap gap-2">
        {canEdit && line.linkId && (line.state === 'Failed' || line.state === 'Rejected') ? (
          <button type="button" className={secondary} disabled={busy} onClick={() => void resend()}>{PRICE.resend}</button>
        ) : null}
        {line.state === 'Rejected' && channelName && safeChannelUrl(channelUrl) ? (
          <a href={safeChannelUrl(channelUrl)!} target="_blank" rel="noopener noreferrer" className={secondary}>{STOCK_ORIGIN.openListing(channelName)}</a>
        ) : null}
        {actions.seeList ? <Link to="/app/catalogo/tabelas-de-preco" className={secondary}>{PRICE.seeList}</Link> : null}
        {actions.minimum && canPricing ? <Link to="/app/precificacao/politica" className={secondary}>{actions.minimum === 'set' ? PRICE.setMinimum : PRICE.adjustMinimum}</Link> : null}
      </div>
    </li>
  )
}

/**
 * "Tabela de preço" e a chave "Enviar preço" (CA 4 e 7) na aba Parâmetros: a tabela da conta (a padrão ou uma do canal Marketplace), a prévia agrupada e a confirmação
 * "Ligar envio de preço" que aponta a prévia vista; desligar confirma com o efeito.
 */
export function PublishPriceSwitch({ account, editable = false }: { account: ChannelAccountDetail; editable?: boolean }) {
  const query = useGetChannelAccountPrice(account.id)
  const head = <dt className="inline-flex items-center text-xs text-muted-foreground">{STOCK.publishPrice}<Dica nome={STOCK.publishPrice} texto={PRICE_DICAS.enviarPreco} /></dt>
  if (query.isPending) return <div aria-busy="true" className="space-y-1">{head}<Skeleton className="h-11" /></div>
  if (query.isError || !query.data) return <div className="space-y-1">{head}<ErrorState title={PRICE.error} onRetry={() => void query.refetch()} /></div>
  return <PriceSwitchBody key={query.data.version} account={account} price={query.data} head={head} editable={editable} />
}

function PriceSwitchBody({ account, price, head, editable }: { account: ChannelAccountDetail; price: AccountPriceDto; head: ReactNode; editable: boolean }) {
  const client = useQueryClient()
  const [listId, setListId] = useState(price.priceListId ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [panel, setPanel] = useState(false)
  const [chosen, setChosen] = useState(false)
  const [changing, setChanging] = useState(false)
  const on = price.publishPriceEnabled
  const store = async (saved: AccountPriceDto) => {
    client.setQueryData(getGetChannelAccountPriceQueryKey(account.id), saved)
    await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(account.id) })
  }
  const saveList = async () => {
    // Revisão M1: com a chave ligada, a troca publica na hora: só com a prévia da tabela nova vista.
    if (on && listId) { setError(undefined); setChanging(true); return }
    setBusy(true)
    setError(undefined)
    try {
      await store(await setChannelAccountPriceList(account.id, { priceListId: listId || null, version: price.version }))
      notifySuccess(PRICE.listSaved)
      setChosen(true)
    } catch (e) {
      setError(problemText(e, 'Não foi possível salvar a tabela. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  const dirty = listId !== (price.priceListId ?? '')
  return (
    <div className="space-y-2">
      {head}
      <dd className="flex flex-wrap items-center gap-2">
        {editable && on ? (
          <ConfirmDialog verb={PRICE.turnOff} done={PRICE.turnedOff} title="Desligar o envio de preço" description={PRICE.turnOffText}
            trigger={<button type="button" role="switch" aria-checked aria-label={STOCK.publishPrice} className={secondary}>Ligado</button>}
            onConfirm={async () => store(await setChannelPublishPrice(account.id, { enabled: false, previewId: null, version: price.version }))} />
        ) : editable ? (
          <button type="button" role="switch" aria-checked={false} aria-label={STOCK.publishPrice} disabled={!price.priceListId || dirty} className={secondary}
            onClick={() => { setError(undefined); setPanel(true) }}>Desligado</button>
        ) : <span className="font-semibold">{on ? 'Ligado' : 'Desligado'}</span>}
      </dd>
      <p className="text-xs text-muted-foreground">{SWITCH_LINES.publishPrice}</p>
      <Field label={PRICE.priceList} hint={PRICE.priceListHint}>
        {(p) => (
          <select {...p} value={listId} disabled={!editable} onChange={(e) => { setListId(e.target.value); setChosen(false) }} className={input}>
            <option value="">{price.options.length === 0 ? PRICE.noPriceList : 'Escolha a tabela'}</option>
            {price.options.map((o) => <option key={o.id} value={o.id}>{o.isDefault ? `${o.name} (padrão)` : o.name}</option>)}
            {price.priceListId && !price.options.some((o) => o.id === price.priceListId) ? <option value={price.priceListId}>{price.priceListName ?? 'Tabela desativada'}</option> : null}
          </select>
        )}
      </Field>
      {price.priceListMissing ? <p role="alert" className="text-xs text-warn-ink">{PRICE.listMissing}</p> : null}
      <FormError message={panel ? undefined : error} />
      <div className="flex flex-wrap items-center gap-2">
        {editable && dirty ? <button type="button" className={primary} disabled={busy || (on && !listId)} onClick={() => void saveList()}>{PRICE.saveList}</button> : null}
        {editable ? <Link to="/app/catalogo/tabelas-de-preco" className="text-xs font-semibold text-primary">{PRICE.createList}</Link> : null}
      </div>
      {!price.priceListId && editable ? <p className="text-xs text-muted-foreground">Escolha a tabela de preço desta conta para poder ligar.</p> : null}
      {chosen && !on && price.priceListId ? <button type="button" className="text-xs font-semibold text-primary" onClick={() => setPanel(true)}>{PRICE.nextAfterList}</button> : null}
      {panel ? <PublishPricePanel account={account} price={price} onClose={(saved) => { setPanel(false); if (saved) void store(saved) }} /> : null}
      {changing ? <ChangeListPanel account={account} price={price} listId={listId} onClose={(saved) => { setChanging(false); if (saved) void store(saved) }} /> : null}
    </div>
  )
}

/**
 * Troca da tabela com "Enviar preço" ligada (revisão M1): a prévia da tabela nova e a confirmação "Trocar tabela", que leva o id da prévia vista. Prévia vencida
 * (409 preview_stale) recarrega. Sem `marketplaces.approve`, as quedas desta troca ficam retidas.
 */
function ChangeListPanel({ account, price, listId, onClose }: { account: ChannelAccountDetail; price: AccountPriceDto; listId: string; onClose: (saved?: AccountPriceDto) => void }) {
  const [preview, setPreview] = useState<PricePreviewDto>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [key, setKey] = useState(0)
  const confirm = async () => {
    if (!preview) return
    setBusy(true)
    setError(undefined)
    try {
      const saved = await setChannelAccountPriceList(account.id, { priceListId: listId, version: price.version, previewId: preview.previewId })
      notifySuccess(PRICE.listChanged)
      onClose(saved)
    } catch (e) {
      if (e instanceof ApiError && (e.code === 'preview_stale' || e.code === 'preview_required')) { setPreview(undefined); setKey(key + 1) }
      setError(problemText(e, 'Não foi possível trocar a tabela. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={PRICE.changeListTitle}
      footer={<button type="button" className={primary} disabled={!preview || busy} onClick={() => void confirm()}>{PRICE.changeList}</button>}>
      <div className="space-y-3">
        <p className="text-sm text-muted-foreground">{PRICE.changeListText}</p>
        <FormError message={error} />
        <PricePreview key={key} accountId={account.id} priceListId={listId} onPreview={setPreview} />
      </div>
    </SidePanel>
  )
}

function PublishPricePanel({ account, price, onClose }: { account: ChannelAccountDetail; price: AccountPriceDto; onClose: (saved?: AccountPriceDto) => void }) {
  const [preview, setPreview] = useState<PricePreviewDto>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [key, setKey] = useState(0)
  const confirm = async () => {
    if (!preview) return
    setBusy(true)
    setError(undefined)
    try {
      const saved = await setChannelPublishPrice(account.id, { enabled: true, previewId: preview.previewId, version: price.version })
      notifySuccess(PRICE.turnedOn)
      onClose(saved)
    } catch (e) {
      // Prévia vencida (409 preview_stale): recarrega e a pessoa confere de novo.
      if (e instanceof ApiError && e.code === 'preview_stale') { setPreview(undefined); setKey(key + 1) }
      setError(problemText(e, 'Não foi possível ligar o envio de preço. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title="Ligar o envio de preço"
      footer={<button type="button" className={primary} disabled={!preview || busy} onClick={() => void confirm()}>{PRICE.turnOn}</button>}>
      <div className="space-y-3">
        <FormError message={error} />
        <PricePreview key={key} accountId={account.id} onPreview={setPreview} />
      </div>
    </SidePanel>
  )
}

/**
 * Prévia agrupada do preço (CA 7): os grupos com a contagem ("12 caem · 30 sobem · 5 abaixo do mínimo…") e, por grupo, "No canal", "Seria publicado", o mínimo e a
 * variação. Quedas acima do limite e lote acima do limite avisam que ficam retidas. A 400 px, cartões.
 */
export function PricePreview({ accountId, priceListId, onPreview }: { accountId: string; priceListId?: string; onPreview: (preview: PricePreviewDto | undefined) => void }) {
  const [group, setGroup] = useState<string | undefined>()
  const [page, setPage] = useState(1)
  const query = useGetChannelPricePreview(accountId, { group, page, pageSize: PAGE_SIZE, ...(priceListId ? { priceListId } : {}) })
  const data = query.data
  useEffect(() => { onPreview(query.isFetching ? undefined : data) }, [data, query.isFetching, onPreview])
  if (query.isPending) return <div aria-busy="true" className="space-y-2"><Skeleton className="h-6 w-3/4" /><Skeleton className="h-40" /></div>
  if (query.isError || !data) return <ErrorState title="Não foi possível montar a prévia." message={query.error instanceof ApiError ? query.error.message : 'Confira a conexão e tente de novo.'} onRetry={() => void query.refetch()} />
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))
  const totals = data.groups.map((g) => `${g.count} ${g.label.toLowerCase()}`).join(' · ')
  return (
    <div className="space-y-3">
      <p className="font-semibold tabular-nums" aria-label="Totais da prévia">{totals || 'Nenhum anúncio vinculado'}</p>
      {data.dropsOverLimit > 0 && !data.canApprove ? (
        <p role="status" className="text-sm"><span className="tabular-nums">{data.dropsOverLimit}</span> {data.dropsOverLimit === 1 ? 'queda passa' : 'quedas passam'} do limite e {data.dropsOverLimit === 1 ? 'fica retida' : 'ficam retidas'} até alguém aprovar.</p>
      ) : null}
      {data.changed > data.batchLimit && !data.canApprove ? (
        <p role="status" className="text-sm">Mais de <span className="tabular-nums">{data.batchLimit}</span> anúncios mudam de preço: as quedas ficam retidas até alguém aprovar.</p>
      ) : null}
      {data.canApprove && (data.dropsOverLimit > 0 || data.changed > data.batchLimit) ? <p className="text-sm text-muted-foreground">Você pode aprovar: confirmar a prévia já aprova as quedas que ela mostra.</p> : null}
      <div role="tablist" aria-label="Grupos da prévia" className="flex flex-wrap gap-1">
        {data.groups.map((g) => (
          <button key={g.key} type="button" role="tab" aria-selected={g.key === data.group} onClick={() => { setGroup(g.key); setPage(1) }}
            className={`min-h-11 rounded-md border px-2 py-1 text-xs font-semibold ${g.key === data.group ? 'border-primary bg-primary/10' : 'border-border bg-card'}`}>
            {g.label} <span className="tabular-nums">({g.count})</span>
          </button>
        ))}
      </div>
      {data.items.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum anúncio neste grupo.</p> : (
        <ul className="space-y-2" aria-label={data.groups.find((g) => g.key === data.group)?.label ?? data.group}>
          {data.items.map((l) => (
            <li key={`${l.listingId}-${l.variationId ?? ''}`} className="grid gap-1 rounded-md border border-border bg-card p-3 text-sm md:grid-cols-[1fr_auto_auto_auto] md:items-center md:gap-4">
              <span className="min-w-0">
                <span className="font-semibold">{l.title}</span>{l.variation ? <span className="text-muted-foreground"> · {l.variation}</span> : null}
                {l.fromPromotion ? <PromotionSeal /> : null}
                <span className="block text-xs text-muted-foreground">{l.productName ? `${l.productCode ?? ''} ${l.productName}`.trim() : l.externalId}</span>
              </span>
              <span className="text-xs md:text-sm"><span className="text-muted-foreground">No canal </span><span className="tabular-nums">{l.channelPrice === null ? 'Não lido' : money(l.channelPrice)}</span></span>
              <span className="text-xs md:text-sm"><span className="text-muted-foreground">Seria publicado </span><b className="tabular-nums">{money(l.target)}</b>
                {l.changePercent !== null && l.changePercent !== 0 ? <span className="ml-1 tabular-nums text-muted-foreground">({signedPercent(l.changePercent)})</span> : null}
                {previewPeakNote(l.peakPublished) ? <span className="block text-xs tabular-nums text-muted-foreground">{previewPeakNote(l.peakPublished)}</span> : null}</span>
              <span className="text-xs md:text-sm"><span className="text-muted-foreground">{PRICE.minimum} </span><span className="tabular-nums">{money(l.minimum)}</span></span>
            </li>
          ))}
        </ul>
      )}
      {pages > 1 ? (
        <nav aria-label="Páginas do grupo" className="flex items-center justify-between gap-2 text-sm">
          <button type="button" className={secondary} disabled={page <= 1} onClick={() => setPage(page - 1)}>Anterior</button>
          <span>Página <span className="tabular-nums">{page}</span> de <span className="tabular-nums">{pages}</span></span>
          <button type="button" className={secondary} disabled={page >= pages} onClick={() => setPage(page + 1)}>Próxima</button>
        </nav>
      ) : null}
    </div>
  )
}

/** Limite de queda do preço (CA 16 e 19): todos leem; só quem tem `marketplaces.approve` muda; de 1% ao teto, nunca desliga. */
export function PriceBreaker({ accountId }: { accountId: string }) {
  const query = useGetChannelAccountPrice(accountId)
  const title = <h2 className="inline-flex items-center font-semibold">{PRICE.breaker}<Dica nome={PRICE.breaker} texto={PRICE_DICAS.limite} /></h2>
  if (query.isPending) return <section aria-busy="true" className="mt-6 max-w-xl space-y-2">{title}<Skeleton className="h-16" /></section>
  if (query.isError || !query.data) return <section className="mt-6 max-w-xl space-y-2">{title}<ErrorState title={PRICE.error} onRetry={() => void query.refetch()} /></section>
  return <PriceBreakerForm key={query.data.version} accountId={accountId} data={query.data} title={title} />
}

function PriceBreakerForm({ accountId, data, title }: { accountId: string; data: AccountPriceDto; title: ReactNode }) {
  const client = useQueryClient()
  const [text, setText] = useState(String(data.priceDropLimitPercent))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const parsed = parseDropLimit(text, data.priceDropLimitCeiling)
  const invalid = typeof parsed === 'string'
  const save = async () => {
    if (invalid) return
    setBusy(true)
    setError(undefined)
    try {
      client.setQueryData(getGetChannelAccountPriceQueryKey(accountId), await setChannelPriceBreaker(accountId, { priceDropLimitPercent: parsed, version: data.version }))
      notifySuccess(PRICE.breakerSaved)
    } catch (e) {
      setError(problemText(e, 'Não foi possível salvar. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <form aria-label={PRICE.breaker} className="mt-6 max-w-xl space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); void save() }}>
      {title}
      <p className="text-sm text-muted-foreground">{PRICE.breakerHint}</p>
      <FormError message={error} />
      <Field label={PRICE.breakerField} hint={`De 1 a ${Math.min(data.priceDropLimitCeiling, DROP_LIMIT_MAX)}. Nunca desliga.`} error={data.canApprove && invalid ? parsed : undefined}>
        {(p) => <input {...p} inputMode="numeric" value={text} disabled={!data.canApprove} onChange={(e) => setText(e.target.value)} className={`${input} tabular-nums`} />}
      </Field>
      {data.canApprove
        ? <button type="submit" className={primary} disabled={busy || invalid}>{PRICE.saveBreaker}</button>
        : <p className="text-xs text-muted-foreground">{PRICE.breakerOnlyApprover}</p>}
    </form>
  )
}

/**
 * Preços retidos (CA 17) na tela Retidos, ao lado dos de estoque: "De R$ 89,90 para R$ 61,00 (−32%)", o mínimo e a causa. Quem tem `marketplaces.approve` aprova
 * ou descarta; aprovar recalcula e confere o mínimo de novo antes de enviar.
 */
export function HeldPricesSection() {
  const query = useListChannelHeldPrices({ pageSize: 200 })
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const title = <h2 className="inline-flex items-center text-lg font-semibold">{PRICE.heldTitle}<Dica nome="Retido" texto={PRICE_DICAS.retido} /></h2>
  if (query.isPending) return <section aria-busy="true" className="space-y-2">{title}<Skeleton className="h-20" /></section>
  if (query.isError || !query.data) return <section className="space-y-2">{title}<ErrorState title={PRICE.heldError} message="Confira a conexão e tente de novo." onRetry={() => void query.refetch()} /></section>
  const { items, canApprove, latestHeldAt } = query.data
  const refresh = () => client.invalidateQueries({ queryKey: getListChannelHeldPricesQueryKey() })
  const approve = async (accountId: string, chosen: HeldDecisionItem[] | null) => {
    setBusy(true)
    setError(undefined)
    try {
      // Revisão A1: a decisão leva o alvo que a pessoa viu; se mudou, 409 held_changed e a lista recarrega.
      const done = await approveChannelHeldPrices(accountId, chosen ? { items: chosen, all: false } : { items: null, all: true, heldUntil: latestHeldAt ?? null })
      notifySuccess(done.count === 1 ? 'Aprovado: o preço sai depois de conferir o mínimo' : `Aprovados ${done.count}: os preços saem depois de conferir o mínimo`)
      await refresh()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível aprovar. Tente de novo.')
      if (e instanceof ApiError && e.status === 409) await refresh()
    } finally {
      setBusy(false)
    }
  }
  const byAccount = new Map<string, HeldPriceDto[]>()
  for (const item of items) byAccount.set(item.accountId, [...(byAccount.get(item.accountId) ?? []), item])
  return (
    <section aria-label={PRICE.heldTitle} className="space-y-3">
      {title}
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      {items.length === 0 ? <p className="text-sm text-muted-foreground">{PRICE.heldEmpty}</p> : (
        <div className="space-y-4">
          {!canApprove ? <p className="text-sm text-muted-foreground">{SEND.heldWaiting}.</p> : null}
          {[...byAccount.entries()].map(([accountId, rows]) => (
            <div key={accountId} className="space-y-2">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 className="font-semibold">{rows[0]?.accountName}</h3>
                {canApprove ? <button type="button" className={primary} disabled={busy} onClick={() => void approve(accountId, null)}>{SEND.approveAll(rows.length)}</button> : null}
              </div>
              <ul className="space-y-2">
                {rows.map((row) => (
                  <li key={row.linkId} className="grid gap-2 rounded-md border border-border border-l-4 border-l-warn bg-card p-3 text-sm md:grid-cols-[1fr_auto_auto_auto] md:items-center md:gap-4">
                    <div className="min-w-0">
                      <Link to="/app/canais/anuncios/$id" params={{ id: row.listingId }} search={{ conta: row.accountId } as never} className="font-semibold text-primary hover:underline">{row.title}</Link>
                      <p className="text-xs text-muted-foreground"><span className="tabular-nums">{row.externalId}</span> · {row.causeLabel}{heldKindLabel(row.kind) ? ` · ${heldKindLabel(row.kind)}` : ''}{row.fromPromotion ? <PromotionSeal /> : null}</p>
                    </div>
                    <div>
                      <p className="font-semibold tabular-nums">{heldPhrase(row.peakPublished ?? row.published, row.target, row.changePercent)}</p>
                      {heldPeakNote(row.peakPublished, row.published) ? <p className="text-xs text-muted-foreground tabular-nums">{heldPeakNote(row.peakPublished, row.published)}</p> : null}
                    </div>
                    <p className="text-xs"><span className="text-muted-foreground">{PRICE.minimum} </span><span className="tabular-nums">{money(row.minimum)}</span></p>
                    {canApprove ? (
                      <div className="flex flex-wrap gap-2">
                        <button type="button" className={primary} disabled={busy} onClick={() => void approve(row.accountId, [heldItem(row)])}>{SEND.approve}</button>
                        <ConfirmDialog verb={SEND.discard} done={PRICE.discarded} title="Descartar o preço retido" description={PRICE.discardConfirm}
                          trigger={<button type="button" className={secondary} disabled={busy}>{SEND.discard}</button>}
                          onConfirm={async () => {
                            try {
                              await discardChannelHeldPrices(row.accountId, { items: [heldItem(row)], all: false })
                            } catch (e) {
                              if (!(e instanceof ApiError && e.status === 409)) throw e
                              setError(e.message)
                            }
                            await refresh()
                          }} />
                      </div>
                    ) : <p className="text-xs text-muted-foreground">{SEND.heldWaiting}</p>}
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      )}
    </section>
  )
}
