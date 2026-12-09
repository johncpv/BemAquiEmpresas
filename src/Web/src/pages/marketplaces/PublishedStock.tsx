import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import {
  approveChannelAccountPublishStock, getGetChannelAccountQueryKey, getListChannelAccountsQueryKey, getListChannelSafetyStockOverridesQueryKey,
  removeChannelSafetyStockOverride, resendChannelLinkStock, setChannelAccountPublishStock, setChannelLinkPublishStock, setChannelSafetyStockOverride, updateChannelAccountStockParameters,
  useChannelAccountOptions, useGetChannelListingPublishedStock, useGetChannelListingStockHistory, useGetChannelStockPreview, useListChannelSafetyStockOverrides, useSearchChannelLinkProducts,
} from '@/api/generated/bemaqui'
import type { ChannelAccountDetail, PublishedStockLineDto, StockPreviewDto, StockPreviewLineDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import {
  GROUP_TITLES, GROUPS, type GroupKey, limitingPhrase, OTHER_SYSTEM_OPTIONS, previewTotals, readAtPhrase, safetyError, STOCK, STOCK_DICAS, stockColumn, stockFormula,
  fixedPhrase, historyLine, SEND, SEND_DICAS, stockLook, SWITCH_LINES,
} from './stock'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const n = (v: number | null | undefined) => (v === null || v === undefined ? '—' : new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 }).format(v))
const PAGE_SIZE = 20

const problemText = (e: unknown, fallback: string) => (e instanceof ApiError && e.code === 'concurrency_conflict'
  ? 'Outra pessoa alterou esta conta. Recarregue a página e refaça a mudança.'
  : e instanceof ApiError ? e.message : fallback)

/** Chip da situação do estoque publicado: texto e ícone, nunca só cor. */
export function StockChip({ state, reason }: { state: string; reason?: string | null }) {
  const { tone, label, Icon } = stockLook(state, reason)
  return <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
}

/** Coluna "Estoque" da lista de anúncios (CA 20): "8 no canal · 10 disponíveis" e o chip. */
export function StockCell({ line, accountId, listingId }: { line: PublishedStockLineDto | null | undefined; accountId: string; listingId: string }) {
  if (!line || line.state === 'Unlinked') return <span className="text-muted-foreground">—</span>
  return (
    <span className="inline-flex flex-col gap-1 md:items-end">
      <Link to="/app/canais/anuncios/$id" params={{ id: listingId }} search={{ conta: accountId } as never} className="font-semibold text-primary tabular-nums hover:underline">{stockColumn(line)}</Link>
      <StockChip state={line.state} reason={line.reason} />
    </span>
  )
}

/**
 * Bloco "O que o canal enxerga" (CA 20) do detalhe do anúncio: a conta feita, o componente que limita o kit, o chip e, com a chave desligada, a legenda
 * "Seria publicado: ainda não enviado ao canal". Estados de carregando, vazio ("Vincule o anúncio…", com "Vincular") e erro.
 */
export function PublishedStockBlock({ accountId, listingId }: { accountId: string; listingId: string }) {
  const query = useGetChannelListingPublishedStock(accountId, listingId)
  const title = <h2 className="inline-flex items-center font-semibold">{STOCK.block}<Dica nome={STOCK.published} texto={STOCK_DICAS.publicado} /></h2>
  if (query.isPending) return <section aria-busy="true" className="space-y-2">{title}<Skeleton className="h-6 w-2/3" /><Skeleton className="h-16" /></section>
  if (query.isError || !query.data) return <section className="space-y-2">{title}<ErrorState title={STOCK.error} message="Confira a conexão e tente de novo." onRetry={() => void query.refetch()} /></section>
  const lines = query.data.filter((l) => l.state !== 'Unlinked' || query.data.length === 1)
  if (lines.every((l) => l.state === 'Unlinked')) {
    return (
      <section className="space-y-2">
        {title}
        <EmptyState title={STOCK.empty} action={<Link to="/app/canais/anuncios" search={{ conta: accountId, vinculo: 'unlinked' } as never} className={primary}>{STOCK.emptyAction}</Link>} />
      </section>
    )
  }
  return (
    <section className="space-y-3">
      {title}
      <ul className="space-y-3">
        {query.data.map((line) => <PublishedLine key={`${line.listingId}-${line.variationId ?? ''}`} line={line} accountId={accountId} onChanged={() => void query.refetch()} />)}
      </ul>
    </section>
  )
}

function PublishedLine({ line, accountId, onChanged }: { line: PublishedStockLineDto; accountId: string; onChanged: () => void }) {
  const canEdit = useCan('marketplaces.edit')
  const [error, setError] = useState<string>()
  const [reviewing, setReviewing] = useState(false)
  const [preview, setPreview] = useState<StockPreviewDto>()
  const [zero, setZero] = useState(false)
  // Volta ao envio com a prévia deste vínculo; se ele vai a zero no canal, "Zerar" é confirmado à parte (revisão, achado 1).
  const goesToZero = line.target === 0 && line.channelQuantityRead && (line.channelQuantity ?? 0) > 0
  const resume = async () => {
    if (!line.linkId || line.linkVersion === null || !preview) return
    setError(undefined)
    try {
      await setChannelLinkPublishStock(accountId, line.linkId, { enabled: true, version: line.linkVersion, previewId: preview.previewId, zeroDecision: goesToZero ? 'Zero' : null })
      notifySuccess('Anúncio de volta ao envio de estoque')
      setReviewing(false)
      onChanged()
    } catch (e) {
      setError(problemText(e, 'Não foi possível mudar. Tente de novo.'))
    }
  }
  const limiting = limitingPhrase(line)
  const fixed = fixedPhrase(line.fixedAt, line.fixedFrom, line.fixedTo)
  const [resending, setResending] = useState(false)
  // "Reenviar estoque" (MKT-00g2 CA 18): sai do erro ou da recusa e volta para a fila, que manda o número do momento.
  const resend = async () => {
    if (!line.linkId) return
    setResending(true)
    setError(undefined)
    try {
      await resendChannelLinkStock(accountId, line.linkId)
      notifySuccess(SEND.resent)
      onChanged()
    } catch (e) {
      setError(problemText(e, 'Não foi possível reenviar. Tente de novo.'))
    } finally {
      setResending(false)
    }
  }
  return (
    <li className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-semibold">{line.variation ?? (line.productName ? `${line.productCode ?? ''} ${line.productName}`.trim() : 'Anúncio')}</span>
        <StockChip state={line.state} reason={line.reason} />
      </div>
      {line.state === 'Unlinked' ? <p className="text-muted-foreground">{STOCK.empty}</p> : (
        <>
          <p className="tabular-nums">{stockFormula(line)}</p>
          {limiting ? <p className="text-xs text-muted-foreground">{limiting}</p> : null}
          {line.reason ? <p className="text-xs text-muted-foreground">{line.reason}</p> : null}
          {line.state === 'Held' ? <p className="inline-flex items-center text-xs font-semibold">{SEND.heldChip}{line.heldCause ? ` · ${line.heldCause}` : ''}<Dica nome="Retido" texto={SEND_DICAS.retido} /></p> : null}
          {fixed ? <p className="inline-flex items-center text-xs">{fixed}<Dica nome="Corrigido pela conferência" texto={SEND_DICAS.corrigido} /></p> : null}
          {canEdit && line.linkId && (line.state === 'Failed' || line.state === 'Rejected') ? (
            <button type="button" className={secondary} disabled={resending} onClick={() => void resend()}>{SEND.resend}</button>
          ) : null}
          {canEdit && !line.publishStock && line.linkId ? <button type="button" className="min-h-11 text-sm font-semibold text-primary" onClick={() => { setZero(false); setReviewing(true) }}>Enviar estoque deste anúncio</button> : null}
          {error && !reviewing ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
          {reviewing && line.linkId ? (
            <SidePanel open onOpenChange={(o) => { if (!o) setReviewing(false) }} title="Pôr o anúncio de volta no envio"
              footer={<button type="button" className={primary} disabled={!preview || (goesToZero && !zero)} onClick={() => void resume()}>Pôr de volta no envio</button>}>
              <div className="space-y-3">
                <FormError message={error} />
                <StockPreview accountId={accountId} change={{ linkId: line.linkId }} onPreview={setPreview} />
                {goesToZero ? (
                  <label className="flex min-h-11 items-center gap-2 text-sm font-semibold"><input type="checkbox" className="size-5" checked={zero} onChange={(e) => setZero(e.target.checked)} />{STOCK.zeroOne}</label>
                ) : null}
              </div>
            </SidePanel>
          ) : null}
          <p className="text-xs text-muted-foreground">No canal hoje: <span className="tabular-nums">{line.channelQuantityRead ? n(line.channelQuantity) : 'Não lido'}</span></p>
          {line.state === 'WouldPublish' ? <p className="text-xs font-semibold">{STOCK.wouldPublish}</p> : null}
          {line.state === 'Pending' && !line.exercised ? <p className="text-xs text-muted-foreground">A conta está pausada ou sem acesso: a decisão fica guardada e nada é enviado.</p> : null}
        </>
      )}
    </li>
  )
}

export interface StockChange { stockLocationId?: string; safetyStockUnits?: number; productId?: string; productUnits?: number; removeOverride?: boolean; linkId?: string }

/**
 * A prévia agrupada (CA 12, 14 e 19): totais no topo, a hora da leitura do canal com "Atualizar" e, por grupo, a lista paginada com anúncio, produto, "No canal hoje" e
 * "Seria publicado". A 400 px, cartões. O identificador da prévia sobe para quem confirma.
 */
export function StockPreview({ accountId, change, onPreview }: { accountId: string; change?: StockChange; onPreview: (preview: StockPreviewDto | undefined) => void }) {
  const [group, setGroup] = useState<GroupKey | undefined>()
  const [page, setPage] = useState(1)
  const query = useGetChannelStockPreview(accountId, { ...change, group, page, pageSize: PAGE_SIZE })
  const data = query.data
  useEffect(() => { onPreview(query.isFetching ? undefined : data) }, [data, query.isFetching, onPreview])
  if (query.isPending) return <div aria-busy="true" className="space-y-2"><Skeleton className="h-6 w-3/4" /><Skeleton className="h-40" /></div>
  if (query.isError || !data) return <ErrorState title="Não foi possível montar a prévia." message={query.error instanceof ApiError ? query.error.message : 'Confira a conexão e tente de novo.'} onRetry={() => void query.refetch()} />
  const counts = (key: string) => data.groups.find((g) => g.key === key)?.count ?? 0
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))
  return (
    <div className="space-y-3">
      <p className="font-semibold tabular-nums" aria-label="Totais da prévia">{previewTotals(data.groups)}</p>
      {change ? <p className="text-sm">Isto muda o estoque publicado de <span className="tabular-nums">{data.changed}</span> {data.changed === 1 ? 'anúncio' : 'anúncios'}</p> : null}
      <p className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
        <span>{readAtPhrase(data.readAt)}</span>
        <button type="button" className="font-semibold text-primary" disabled={query.isFetching} onClick={() => void query.refetch()}>{STOCK.refresh}</button>
      </p>
      <div role="tablist" aria-label="Grupos da prévia" className="flex flex-wrap gap-1">
        {GROUPS.filter((g) => counts(g) > 0 || g === data.group).map((g) => (
          <button key={g} type="button" role="tab" aria-selected={g === data.group} onClick={() => { setGroup(g); setPage(1) }}
            className={`min-h-11 rounded-md border px-2 py-1 text-xs font-semibold ${g === data.group ? 'border-primary bg-primary/10' : 'border-border bg-card'}`}>
            {GROUP_TITLES[g]} <span className="tabular-nums">({counts(g)})</span>
          </button>
        ))}
      </div>
      {data.items.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum anúncio neste grupo.</p> : (
        <>
          <table className="hidden w-full text-sm md:table">
            <caption className="sr-only">{GROUP_TITLES[data.group as GroupKey] ?? data.group}</caption>
            <thead>
              <tr className="border-b border-border text-left text-xs uppercase text-muted-foreground">
                <th scope="col" className="py-2 pr-3 font-semibold">Anúncio</th>
                <th scope="col" className="py-2 pr-3 font-semibold">Produto</th>
                <th scope="col" className="py-2 pr-3 text-right font-semibold">No canal hoje</th>
                <th scope="col" className="py-2 text-right font-semibold">{data.group === 'Excluded' ? 'Motivo' : 'Seria publicado'}</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((l) => (
                <tr key={`${l.listingId}-${l.variationId ?? ''}`} className="border-b border-border align-top">
                  <td className="py-2 pr-3"><PreviewTitle line={l} /></td>
                  <td className="py-2 pr-3">{l.productName ? <><b className="tabular-nums">{l.productCode}</b> {l.productName}</> : '—'}</td>
                  <td className="py-2 pr-3 text-right tabular-nums">{l.channelQuantityRead ? n(l.channelQuantity) : 'Não lido'}</td>
                  <td className="py-2 text-right tabular-nums">{l.excludedReason ?? n(l.target)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <ul className="space-y-2 md:hidden" aria-label={GROUP_TITLES[data.group as GroupKey] ?? data.group}>
            {data.items.map((l) => (
              <li key={`${l.listingId}-${l.variationId ?? ''}`} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
                <PreviewTitle line={l} />
                {l.productName ? <p><b className="tabular-nums">{l.productCode}</b> {l.productName}</p> : null}
                <p className="text-xs">No canal hoje <span className="tabular-nums">{l.channelQuantityRead ? n(l.channelQuantity) : 'Não lido'}</span> · {l.excludedReason ?? <>Seria publicado <span className="tabular-nums">{n(l.target)}</span></>}</p>
              </li>
            ))}
          </ul>
        </>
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

function PreviewTitle({ line }: { line: StockPreviewLineDto }) {
  return (
    <span className="block">
      <span className="font-semibold">{line.title}</span>{line.variation ? <span className="text-muted-foreground"> · {line.variation}</span> : null}
      <span className="block text-xs text-muted-foreground tabular-nums">{line.externalId}</span>
    </span>
  )
}

/** Chave "Enviar preço" (CA 8): desabilitada até a MKT-00h. */
export function PublishPriceSwitch({ account }: { account: ChannelAccountDetail }) {
  return (
    <div className="space-y-1">
      <dt className="inline-flex items-center text-xs text-muted-foreground">{STOCK.publishPrice}<Dica nome={STOCK.publishPrice} texto={STOCK_DICAS.enviarPreco} /></dt>
      <dd className="flex flex-wrap items-center gap-2">
        <button type="button" role="switch" aria-checked={account.publishPriceEnabled} aria-label={STOCK.publishPrice} disabled
          className="inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold opacity-60">{account.publishPriceEnabled ? 'Ligado' : 'Desligado'}</button>
      </dd>
      <p className="text-xs text-muted-foreground">{SWITCH_LINES.publishPrice}</p>
      <p className="text-xs font-semibold">{STOCK.priceLater}</p>
    </div>
  )
}

/**
 * Chave "Enviar estoque" (CA 8 a 16): ligar abre o painel com a pergunta do outro sistema, a prévia agrupada e a escolha para os que vão a zero; desligar confirma
 * com o efeito. "Aguardando aprovação" mostra "Aprovar e ligar" a quem tem `marketplaces.approve`.
 */
export function PublishStockSwitch({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const canApprove = useCan('marketplaces.approve')
  const [mode, setMode] = useState<'on' | 'approve' | null>(null)
  const [done, setDone] = useState(false)
  const on = account.publishStockEnabled
  const awaiting = !!account.publishStockAwaitingApproval
  const blocked = !account.importOrdersEnabled
  const refresh = async (saved: ChannelAccountDetail) => {
    client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
    await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
  }
  const label = on ? 'Ligado' : awaiting ? STOCK.awaitingApproval : 'Desligado'
  return (
    <div className="space-y-1">
      <dt className="inline-flex items-center text-xs text-muted-foreground">{STOCK.publishStock}<Dica nome={STOCK.publishStock} texto={STOCK_DICAS.enviarEstoque} /></dt>
      <dd className="flex flex-wrap items-center gap-2">
        {editable && (on || awaiting) ? (
          <ConfirmDialog verb="Desligar" done="Envio de estoque desligado" title="Desligar o envio de estoque"
            description="O sistema para de mandar o estoque publicado a esta conta. O canal fica com o último número enviado."
            trigger={<button type="button" role="switch" aria-checked={on} aria-label={STOCK.publishStock} className={secondary}>{label}</button>}
            onConfirm={async () => refresh(await setChannelAccountPublishStock(account.id, { enabled: false, previewId: null, zeroDecision: null, otherSystem: null, understood: false, version: account.version }))} />
        ) : editable ? (
          <button type="button" role="switch" aria-checked={false} aria-label={STOCK.publishStock} disabled={blocked} className={secondary} onClick={() => { setDone(false); setMode('on') }}>{label}</button>
        ) : <span className="font-semibold">{label}</span>}
        {awaiting && canApprove && account.channelReleased && account.status !== 'Disconnected' ? <button type="button" className={primary} onClick={() => { setDone(false); setMode('approve') }}>{STOCK.approve}</button> : null}
      </dd>
      <p className="text-xs text-muted-foreground">{SWITCH_LINES.publishStock}</p>
      {blocked && !on && editable ? <p className="text-xs text-warn-ink">Ligue &apos;Importar pedidos&apos; antes: sem os pedidos, o sistema devolveria ao canal a unidade que já foi vendida lá.</p> : null}
      {on || done ? <Link to="/app/canais/anuncios" search={{ conta: account.id } as never} className="text-xs font-semibold text-primary">{STOCK.nextAfterTurnOn}</Link> : null}
      {mode ? <PublishStockPanel account={account} mode={mode} onClose={(saved) => { setMode(null); if (saved) { setDone(true); void refresh(saved) } }} /> : null}
    </div>
  )
}

function PublishStockPanel({ account, mode, onClose }: { account: ChannelAccountDetail; mode: 'on' | 'approve'; onClose: (saved?: ChannelAccountDetail) => void }) {
  const canApprove = useCan('marketplaces.approve')
  const [preview, setPreview] = useState<StockPreviewDto>()
  const [otherSystem, setOtherSystem] = useState<string>(mode === 'approve' ? (account.otherSystemUpdatesStock ?? 'No') : '')
  const [understood, setUnderstood] = useState(mode === 'approve')
  const [zero, setZero] = useState<'Zero' | 'Hold' | ''>('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [key, setKey] = useState(0)
  const toZero = preview?.groups.find((g) => g.key === 'ToZero')?.count ?? 0
  // A escolha de quem pediu vem marcada para o aprovador enquanto o grupo "vão a zero" for o mesmo; mudou, ele escolhe de novo (achado 3).
  const choice = zero || (mode === 'approve' ? ((preview?.requestedZeroDecision as 'Zero' | 'Hold' | null | undefined) ?? '') : '')
  const ready = !!preview && !!otherSystem && (otherSystem !== 'Unknown' || understood) && (toZero === 0 || !!choice)
  const confirm = async () => {
    if (!preview) return
    setBusy(true)
    setError(undefined)
    try {
      const saved = mode === 'approve'
        ? await approveChannelAccountPublishStock(account.id, { previewId: preview.previewId, zeroDecision: toZero > 0 ? choice : null, version: account.version })
        : await setChannelAccountPublishStock(account.id, { enabled: true, previewId: preview.previewId, zeroDecision: toZero > 0 ? choice : null, otherSystem, understood, version: account.version })
      notifySuccess(saved.publishStockEnabled ? 'Envio de estoque ligado' : STOCK.awaitingApproval)
      onClose(saved)
    } catch (e) {
      if (e instanceof ApiError && e.code === 'preview_stale') { setPreview(undefined); setKey(key + 1) }
      setError(problemText(e, 'Não foi possível ligar o envio. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={mode === 'approve' ? 'Aprovar o envio de estoque' : 'Ligar o envio de estoque'}
      footer={<button type="button" className={primary} disabled={!ready || busy} onClick={() => void confirm()}>{mode === 'approve' ? STOCK.approve : STOCK.turnOn}</button>}>
      <div className="space-y-4">
        <FormError message={error} />
        {mode === 'on' ? (
          <fieldset className="space-y-2">
            <legend className="text-sm font-semibold">{STOCK.otherSystem}</legend>
            {OTHER_SYSTEM_OPTIONS.map((o) => (
              <label key={o.value} className="flex min-h-11 items-center gap-2 text-sm">
                <input type="radio" name="other-system" value={o.value} checked={otherSystem === o.value} onChange={() => setOtherSystem(o.value)} className="size-5" />{o.label}
              </label>
            ))}
            {otherSystem === 'Unknown' ? (
              <div className="space-y-2 rounded-md border border-warn bg-card p-3 text-sm">
                <p>{STOCK.otherSystemRisk}</p>
                <label className="flex min-h-11 items-center gap-2 font-semibold"><input type="checkbox" className="size-5" checked={understood} onChange={(e) => setUnderstood(e.target.checked)} />{STOCK.understood}</label>
              </div>
            ) : null}
          </fieldset>
        ) : null}
        <StockPreview key={key} accountId={account.id} onPreview={setPreview} />
        {toZero > 0 ? (
          <fieldset className="space-y-2 rounded-md border border-crit-soft bg-card p-3">
            <legend className="text-sm font-semibold">{toZero} {toZero === 1 ? 'anúncio vai' : 'anúncios vão'} a zero no canal</legend>
            {mode === 'approve' && preview?.requestedZeroDecision ? <p className="text-xs text-muted-foreground">{STOCK.requestedBy}: {preview.requestedZeroDecision === 'Hold' ? 'deixar fora por enquanto' : 'zerar'}.</p> : null}
            <label className="flex min-h-11 items-center gap-2 text-sm"><input type="radio" name="zero" className="size-5" checked={choice === 'Zero'} onChange={() => setZero('Zero')} />Zerar estes {toZero} anúncios</label>
            <label className="flex min-h-11 items-center gap-2 text-sm"><input type="radio" name="zero" className="size-5" checked={choice === 'Hold'} onChange={() => setZero('Hold')} />Deixar estes {toZero} fora por enquanto</label>
          </fieldset>
        ) : null}
        {preview?.needsApproval && !canApprove && mode === 'on' ? (
          <p role="status" className="text-sm">Acima de <span className="tabular-nums">{preview.batchLimit}</span> anúncios, a chave fica &quot;{STOCK.awaitingApproval}&quot; até alguém com permissão de aprovar confirmar. Nada é enviado antes disso.</p>
        ) : null}
      </div>
    </SidePanel>
  )
}

/**
 * Local de estoque (com a chave ligada) e reserva de segurança da conta (CA 3 e 17). Com "Enviar estoque" ligada, a mudança mostra a prévia ("Isto muda o estoque
 * publicado de N anúncios") e só grava com "Aplicar e reenviar". Depois de salvar, o próximo passo é "Conferir o estoque publicado".
 */
export function StockParameters({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const live = account.publishStockEnabled || !!account.publishStockAwaitingApproval
  const options = useChannelAccountOptions({ query: { enabled: editable && live } })
  const [safety, setSafety] = useState(String(account.safetyStockUnits ?? 0))
  const [locationId, setLocationId] = useState(account.stockLocationId ?? '')
  const [reviewing, setReviewing] = useState(false)
  const [preview, setPreview] = useState<StockPreviewDto>()
  const [zero, setZero] = useState<ZeroDecision>('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [saved, setSaved] = useState(false)
  const zeroCount = account.publishStockEnabled ? toZeroOf(preview) : 0
  const fieldError = safetyError(safety)
  const dirty = safety.trim() !== String(account.safetyStockUnits ?? 0) || locationId !== (account.stockLocationId ?? '')
  const change: StockChange = { safetyStockUnits: Number(safety), stockLocationId: locationId || undefined }
  const save = async (previewId: string | null) => {
    setBusy(true)
    setError(undefined)
    try {
      const next = await updateChannelAccountStockParameters(account.id, { stockLocationId: locationId || null, safetyStockUnits: Number(safety), previewId, version: account.version, zeroDecision: zeroCount > 0 ? zero : null })
      client.setQueryData(getGetChannelAccountQueryKey(account.id), next)
      notifySuccess('Reserva de segurança salva')
      setReviewing(false)
      setSaved(true)
    } catch (e) {
      setError(problemText(e, 'Não foi possível salvar. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <>
    <form aria-label={STOCK.published} className="mt-6 max-w-xl space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); if (fieldError || !dirty) return; if (live) setReviewing(true); else void save(null) }}>
      <h2 className="inline-flex items-center font-semibold">{STOCK.published}<Dica nome={STOCK.published} texto={STOCK_DICAS.publicado} /></h2>
      <FormError message={reviewing ? undefined : error} />
      {live ? (
        <Field label={STOCK.location}>
          {(p) => (
            <select {...p} value={locationId} disabled={!editable} onChange={(e) => setLocationId(e.target.value)} className={input}>
              <option value="">{account.stockLocationName ?? 'Sem local'}</option>
              {(options.data?.stockLocations ?? []).filter((l) => l.id !== account.stockLocationId).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
              {account.stockLocationId ? <option value={account.stockLocationId} hidden>{account.stockLocationName}</option> : null}
            </select>
          )}
        </Field>
      ) : null}
      <Field label={STOCK.safety} dica={STOCK_DICAS.reserva} hint="Em unidades. Nunca é publicada." error={fieldError ?? undefined}>
        {(p) => <input {...p} inputMode="numeric" value={safety} disabled={!editable} onChange={(e) => { setSafety(e.target.value); setSaved(false) }} className={`${input} tabular-nums`} />}
      </Field>
      {editable ? <button type="submit" className={primary} disabled={busy || !dirty || !!fieldError}>{live ? 'Ver o que muda' : 'Salvar reserva'}</button> : null}
      {saved ? <p className="text-sm"><Link to="/app/canais/anuncios" search={{ conta: account.id } as never} className="font-semibold text-primary">{STOCK.nextAfterSafety}</Link></p> : null}
      {reviewing ? (
        <SidePanel open onOpenChange={(o) => { if (!o) setReviewing(false) }} title="Isto muda o estoque publicado"
          footer={<button type="button" className={primary} disabled={!preview || busy || (zeroCount > 0 && !zero)} onClick={() => void save(preview?.previewId ?? null)}>{STOCK.apply}</button>}>
          <div className="space-y-3">
            <FormError message={error} />
            <StockPreview accountId={account.id} change={change} onPreview={setPreview} />
            <ZeroChoice count={zeroCount} value={zero} onChange={setZero} />
          </div>
        </SidePanel>
      ) : null}
    </form>
    <SafetyOverrides account={account} editable={editable} />
    </>
  )
}

/** Reserva por produto (CA 3): vence a da conta. Com a chave ligada, cada mudança passa pela prévia. */
function SafetyOverrides({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const query = useListChannelSafetyStockOverrides(account.id)
  const live = account.publishStockEnabled || !!account.publishStockAwaitingApproval
  const [search, setSearch] = useState('')
  const [picked, setPicked] = useState<{ id: string; name: string } | null>(null)
  const [units, setUnits] = useState('0')
  const [pending, setPending] = useState<{ productId: string; units?: number; remove?: boolean } | null>(null)
  const [preview, setPreview] = useState<StockPreviewDto>()
  const [zero, setZero] = useState<ZeroDecision>('')
  const [error, setError] = useState<string>()
  const zeroCount = account.publishStockEnabled ? toZeroOf(preview) : 0
  const products = useSearchChannelLinkProducts({ q: search }, { query: { enabled: editable && search.length >= 2 && !picked } })
  const run = async (change: { productId: string; units?: number; remove?: boolean }, previewId: string | null) => {
    setError(undefined)
    try {
      const list = change.remove
        ? await removeChannelSafetyStockOverride(account.id, change.productId, { previewId: previewId ?? undefined, zeroDecision: zeroCount > 0 && zero ? zero : undefined })
        : await setChannelSafetyStockOverride(account.id, change.productId, { units: change.units ?? 0, previewId, zeroDecision: zeroCount > 0 ? zero : null })
      client.setQueryData(getListChannelSafetyStockOverridesQueryKey(account.id), list)
      notifySuccess(change.remove ? 'Reserva do produto removida' : 'Reserva do produto salva')
      setPending(null)
      setPicked(null)
      setSearch('')
    } catch (e) {
      setError(problemText(e, 'Não foi possível salvar. Tente de novo.'))
    }
  }
  const ask = (change: { productId: string; units?: number; remove?: boolean }) => (live ? setPending(change) : void run(change, null))
  const unitsProblem = safetyError(units)
  return (
    <section aria-label={STOCK.overrides} className="space-y-2 pt-2">
      <h3 className="text-sm font-semibold">{STOCK.overrides}</h3>
      <FormError message={pending ? undefined : error} />
      {query.isPending ? <Skeleton className="h-10" /> : query.isError ? <ErrorState title="Não foi possível carregar a reserva por produto." onRetry={() => void query.refetch()} /> : (
        query.data.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum produto com reserva própria: todos usam a da conta.</p> : (
          <ul className="space-y-1">
            {query.data.map((o) => (
              <li key={o.productId} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-card p-2 text-sm">
                <span><b className="tabular-nums">{o.productCode}</b> {o.productName} · reserva <span className="tabular-nums">{n(o.units)}</span></span>
                {editable ? <button type="button" className="min-h-11 text-sm font-semibold text-primary" onClick={() => ask({ productId: o.productId, remove: true })}>Remover</button> : null}
              </li>
            ))}
          </ul>
        )
      )}
      {editable ? (
        <div className="grid gap-2 sm:grid-cols-[1fr_8rem_auto] sm:items-end">
          <Field label="Produto">
            {(p) => picked
              ? <button {...p} type="button" className={`${input} text-left`} onClick={() => setPicked(null)}>{picked.name}</button>
              : <input {...p} value={search} placeholder="Código ou nome" onChange={(e) => setSearch(e.target.value)} className={input} />}
          </Field>
          <Field label="Reserva" error={unitsProblem ?? undefined}>
            {(p) => <input {...p} inputMode="numeric" value={units} onChange={(e) => setUnits(e.target.value)} className={`${input} tabular-nums`} />}
          </Field>
          <button type="button" className={secondary} disabled={!picked || !!unitsProblem} onClick={() => picked && ask({ productId: picked.id, units: Number(units) })}>Salvar reserva do produto</button>
          {!picked && search.length >= 2 && products.data ? (
            <ul className="sm:col-span-3 space-y-1">
              {products.data.slice(0, 8).map((o) => (
                <li key={o.productId}><button type="button" className="min-h-11 w-full rounded-md border border-border bg-card px-2 text-left text-sm" onClick={() => setPicked({ id: o.productId, name: `${o.code} ${o.name}` })}><b className="tabular-nums">{o.code}</b> {o.name}</button></li>
              ))}
            </ul>
          ) : null}
        </div>
      ) : null}
      {pending ? (
        <SidePanel open onOpenChange={(o) => { if (!o) setPending(null) }} title="Isto muda o estoque publicado"
          footer={<button type="button" className={primary} disabled={!preview || (zeroCount > 0 && !zero)} onClick={() => void run(pending, preview?.previewId ?? null)}>{STOCK.apply}</button>}>
          <div className="space-y-3">
            <FormError message={error} />
            <StockPreview accountId={account.id} change={{ productId: pending.productId, productUnits: pending.units, removeOverride: pending.remove }} onPreview={setPreview} />
            <ZeroChoice count={zeroCount} value={zero} onChange={setZero} />
          </div>
        </SidePanel>
      ) : null}
    </section>
  )
}

type ZeroDecision = 'Zero' | 'Hold' | ''

const toZeroOf = (preview: StockPreviewDto | undefined) => preview?.groups.find((g) => g.key === 'ToZero')?.count ?? 0

/** "Aplicar e reenviar" com anúncios indo a zero (revisão, achado 2): a mesma escolha própria de ligar a chave. */
function ZeroChoice({ count, value, onChange }: { count: number; value: ZeroDecision; onChange: (v: ZeroDecision) => void }) {
  if (count === 0) return null
  return (
    <fieldset className="space-y-2 rounded-md border border-crit-soft bg-card p-3">
      <legend className="text-sm font-semibold">{count} {count === 1 ? 'anúncio vai' : 'anúncios vão'} a zero no canal</legend>
      <label className="flex min-h-11 items-center gap-2 text-sm"><input type="radio" name="zero-apply" className="size-5" checked={value === 'Zero'} onChange={() => onChange('Zero')} />Zerar estes {count} anúncios</label>
      <label className="flex min-h-11 items-center gap-2 text-sm"><input type="radio" name="zero-apply" className="size-5" checked={value === 'Hold'} onChange={() => onChange('Hold')} />Deixar estes {count} fora por enquanto</label>
    </fieldset>
  )
}

/** Histórico de envios do anúncio (MKT-00g2 CA 21): o que houve, a causa e os números, os mais novos primeiro. */
export function StockHistory({ accountId, listingId }: { accountId: string; listingId: string }) {
  const query = useGetChannelListingStockHistory(accountId, listingId)
  const title = <h2 className="font-semibold">{SEND.history}</h2>
  if (query.isPending) return <section aria-busy="true" className="space-y-2">{title}<Skeleton className="h-6" /><Skeleton className="h-6" /></section>
  if (query.isError || !query.data) return <section className="space-y-2">{title}<ErrorState title={SEND.historyError} message="Tente de novo em instantes." onRetry={() => void query.refetch()} /></section>
  return (
    <section className="space-y-2">
      {title}
      {query.data.length === 0 ? <p className="text-sm text-muted-foreground">{SEND.historyEmpty}</p> : (
        <ul className="space-y-1 text-sm">
          {query.data.map((h) => (
            <li key={`${h.linkId}-${h.at}-${h.outcome}`} className="flex flex-wrap gap-x-3">
              <time dateTime={h.at} className="tabular-nums text-muted-foreground">{new Date(h.at).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', dateStyle: 'short', timeStyle: 'short' })}</time>
              <span className="tabular-nums">{historyLine(h.outcome, h.causeLabel, h.from, h.to)}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
