import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  activateChannelListing, approveChannelListingRequest, batchChannelListingStatus, batchCloseChannelListings, closeChannelListing, getGetChannelListingQueryKey,
  getListChannelListingsQueryKey, getListHeldChannelListingRequestsQueryKey, pauseChannelListing, refuseChannelListingRequest, useListHeldChannelListingRequests,
} from '@/api/generated/bemaqui'
import type { ListingDto, ListingStatusResultDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { useCan } from '@/pages/use-can'
import {
  batchPhrase, CHANGED_IN_CHANNEL, CLOSE_CONFIRM, PAUSED_BY_YOU, requestedLabel, STATUS_ACTIONS, STATUS_DICAS, statusActions, type StatusAction,
} from './listingStatus'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const NARROW = '(max-width: 400px)'

/** A situação do anúncio (CA 7 e 13): o texto do servidor ("Pausado por você"), o pedido a caminho, o motivo da recusa e "Alterado no canal". */
export function ListingSituationNotes({ listing }: { listing: ListingDto }) {
  const requested = requestedLabel(listing.requestedStatus)
  return (
    <div className="mt-1 space-y-1">
      {listing.statusLabel === PAUSED_BY_YOU ? <span className="inline-flex items-center text-xs">{PAUSED_BY_YOU}<Dica nome={PAUSED_BY_YOU} texto={STATUS_DICAS.pausadoPorVoce} /></span> : null}
      {requested ? <p className="text-xs text-muted-foreground">{requested}</p> : null}
      {listing.statusNote ? <p className="text-xs text-muted-foreground">{listing.statusNote}</p> : null}
      {listing.changedInChannel ? (
        <span className="inline-flex items-center"><StatusChip tone="warn">{CHANGED_IN_CHANNEL}</StatusChip><Dica nome={CHANGED_IN_CHANNEL} texto={STATUS_DICAS.alteradoNoCanal} /></span>
      ) : null}
    </div>
  )
}

function useRefresh(accountId: string) {
  const client = useQueryClient()
  return () => Promise.all([
    client.invalidateQueries({ queryKey: getListChannelListingsQueryKey(accountId).slice(0, 1) }),
    client.invalidateQueries({ queryKey: getGetChannelListingQueryKey(accountId, '').slice(0, 1) }),
    client.invalidateQueries({ queryKey: getListHeldChannelListingRequestsQueryKey(accountId) }),
  ])
}

const call = (action: StatusAction, accountId: string, listingId: string) =>
  action === 'Pause' ? pauseChannelListing(accountId, listingId) : action === 'Activate' ? activateChannelListing(accountId, listingId) : closeChannelListing(accountId, listingId)

/**
 * Pausar, reativar e encerrar um anúncio (CA 7 a 9 e 13), com `marketplaces.publish`: só as ações que o servidor manda para a situação (nunca "Reativar" em
 * encerrado). Encerrar confirma com o mesmo verbo; o 2FA no ato vem do servidor (o passo do código abre sozinho). O resultado fica em `aria-live`. A 400 px, as
 * ações vão para um menu.
 */
export function ListingStatusActions({ accountId, listing }: { accountId: string; listing: ListingDto }) {
  const canPublish = useCan('marketplaces.publish')
  const narrow = useMediaQuery(NARROW)
  const refresh = useRefresh(accountId)
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [closing, setClosing] = useState(false)
  const actions = statusActions(listing.actions)
  if (!canPublish || actions.length === 0) return message ? <p role="status" aria-live="polite" className="text-xs">{message}</p> : null

  const run = async (action: StatusAction) => {
    setBusy(true)
    setMessage(null)
    try {
      const result = await call(action, accountId, listing.id)
      setMessage(resultMessage(result))
      await refresh()
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : `Não foi possível ${STATUS_ACTIONS[action].verb.toLowerCase()}. Tente de novo.`)
    } finally {
      setBusy(false)
    }
  }
  const buttons = actions.map((a) => a === 'Close'
    ? <button key={a} type="button" className={secondary} disabled={busy} onClick={() => setClosing(true)} aria-label={`Encerrar ${listing.title}`}>Encerrar</button>
    : <button key={a} type="button" className={secondary} disabled={busy} onClick={() => void run(a)} aria-label={`${STATUS_ACTIONS[a].verb} ${listing.title}`}>{STATUS_ACTIONS[a].verb}</button>)
  return (
    <div className="space-y-1">
      {narrow ? (
        <details className="relative">
          <summary className={`${secondary} cursor-pointer list-none`}>Ações</summary>
          <div className="mt-1 flex flex-col gap-1">{buttons}</div>
        </details>
      ) : <div className="flex flex-wrap items-center gap-2">{buttons}{actions.includes('Close') ? <Dica nome="Encerrar" texto={STATUS_DICAS.encerrar} /> : null}</div>}
      <p role="status" aria-live="polite" className="text-xs">{message}</p>
      <ConfirmDialog open={closing} onOpenChange={setClosing} verb="Encerrar" done="Pedido de encerramento enviado" title="Encerrar o anúncio?" destructive
        description={CLOSE_CONFIRM}
        onConfirm={async () => { const result = await closeChannelListing(accountId, listing.id); setMessage(resultMessage(result)); await refresh() }} />
    </div>
  )
}

function resultMessage(result: ListingStatusResultDto): string {
  return [result.message, ...result.warnings].join(' ')
}

/**
 * Pausar, reativar ou encerrar os anúncios marcados (CA 10). Acima do limite de lote da conta, quem não aprova deixa o pedido retido, com a lista. Encerrar em
 * lote confirma e pede o 2FA de quem pede.
 */
export function ListingBatchStatusBar({ accountId, selected, onDone }: { accountId: string; selected: string[]; onDone: () => void }) {
  const canPublish = useCan('marketplaces.publish')
  const refresh = useRefresh(accountId)
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [closing, setClosing] = useState(false)
  if (!canPublish) return null
  const finish = async (result: ListingStatusResultDto) => {
    setMessage(`${result.message} ${batchPhrase(result.accepted, result.skipped.length)}.`)
    onDone()
    await refresh()
  }
  const run = async (action: 'Pause' | 'Activate') => {
    setBusy(true)
    try {
      await finish(await batchChannelListingStatus(accountId, { action, listingIds: selected }))
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível pedir a mudança. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="space-y-1">
      {selected.length > 0 ? (
        <div className="flex flex-wrap items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
          <span><span className="tabular-nums">{selected.length}</span> {selected.length === 1 ? 'anúncio marcado' : 'anúncios marcados'}</span>
          <button type="button" className={secondary} disabled={busy} onClick={() => void run('Pause')}>Pausar</button>
          <button type="button" className={secondary} disabled={busy} onClick={() => void run('Activate')}>Reativar</button>
          <button type="button" className={secondary} disabled={busy} onClick={() => setClosing(true)}>Encerrar</button>
        </div>
      ) : null}
      <p role="status" aria-live="polite" className="text-sm">{message}</p>
      <ConfirmDialog open={closing} onOpenChange={setClosing} verb="Encerrar" done="Pedido de encerramento enviado" title={`Encerrar ${selected.length} anúncios?`} destructive
        description={CLOSE_CONFIRM} onConfirm={async () => finish(await batchCloseChannelListings(accountId, { listingIds: selected }))} />
    </div>
  )
}

/** Os pedidos retidos da conta (CA 10): a lista dos anúncios e, para quem aprova, "Aprovar" e "Recusar" (encerrar pede o 2FA de quem aprova). */
export function HeldListingRequests({ accountId }: { accountId: string }) {
  const query = useListHeldChannelListingRequests(accountId)
  const canApprove = useCan('marketplaces.approve')
  const refresh = useRefresh(accountId)
  const [message, setMessage] = useState<string | null>(null)
  if (!query.data || query.data.length === 0) return message ? <p role="status" aria-live="polite" className="text-sm">{message}</p> : null
  return (
    <section aria-label="Pedidos retidos para aprovar" className="space-y-2 rounded-md border border-l-4 border-border border-l-warn bg-card p-3 text-sm">
      <h2 className="font-semibold">Pedidos retidos para aprovar</h2>
      <ul className="space-y-2">
        {query.data.map((r) => (
          <li key={r.id} className="space-y-1">
            <p><b>{r.actionLabel}</b> <span className="tabular-nums">{r.count}</span> {r.count === 1 ? 'anúncio' : 'anúncios'}</p>
            <p className="text-xs text-muted-foreground">{r.listings.map((l) => l.title).join(' · ')}</p>
            {r.state === 'Expired' ? (
              <p className="inline-flex items-center gap-2 text-xs text-muted-foreground"><StatusChip tone="neutral">Expirado</StatusChip>Ficou mais de 7 dias sem aprovação: peça de novo.</p>
            ) : canApprove ? (
              <div className="flex flex-wrap gap-2">
                <ConfirmDialog verb="Aprovar" done="Pedido aprovado" title={`Aprovar: ${r.actionLabel.toLowerCase()} ${r.count} anúncios?`}
                  description={r.twoFactorRequired ? CLOSE_CONFIRM : 'Os anúncios vão para o canal pela fila.'}
                  onConfirm={async () => { const result = await approveChannelListingRequest(accountId, r.id, { version: r.version }); setMessage(result.message); await refresh() }}
                  trigger={<button type="button" className={secondary}>Aprovar</button>} />
                <ConfirmDialog verb="Recusar" done="Pedido recusado" title="Recusar o pedido?" description="Nada é enviado ao canal."
                  onConfirm={async () => { const result = await refuseChannelListingRequest(accountId, r.id, { version: r.version }); setMessage(result.message); await refresh() }}
                  trigger={<button type="button" className={secondary}>Recusar</button>} />
              </div>
            ) : <p className="text-xs text-muted-foreground">Aguardando quem tem Aprovar.</p>}
          </li>
        ))}
      </ul>
      <p role="status" aria-live="polite">{message}</p>
    </section>
  )
}
