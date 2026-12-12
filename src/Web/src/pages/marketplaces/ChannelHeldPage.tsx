import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { approveChannelHeldStock, discardChannelHeldStock, getListChannelHeldStockQueryKey, useGetChannelStockSendSummary, useListChannelHeldStock } from '@/api/generated/bemaqui'
import type { HeldDecisionItem, HeldStockDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { PageHeading } from '@/shell/PageHeading'
import { HeldPricesSection } from './PublishedPrice'
import { heldItem, latencyPhrase, SEND, SEND_DICAS, signedDifference } from './stock'

const primary = 'inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center justify-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const n = (v: number | null | undefined) => (v === null || v === undefined ? '—' : new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 }).format(v))

/**
 * Canais de venda → Retidos (MKT-00g2 CA 17 e 21): os envios de estoque que o disjuntor segurou, por conta, com "No canal", "Seria publicado", a diferença e a causa.
 * Quem tem <c>marketplaces.approve</c> aprova (um, vários ou todos) ou descarta; os demais leem e veem "Aguarda aprovação de quem administra". Aprovado um lote, o
 * próximo passo é "Ver o estoque publicado". A 400 px cada envio é um cartão com "Aprovar" em botão de 44 px.
 */
export function ChannelHeldPage() {
  const query = useListChannelHeldStock({ pageSize: 200 })
  const client = useQueryClient()
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [error, setError] = useState<string>()
  const [next, setNext] = useState<string>()
  const [busy, setBusy] = useState(false)
  const heading = <PageHeading title={SEND.heldTitle} description="Envios de estoque e de preço que esperam alguém conferir antes de ir ao canal." />
  if (query.isPending) return <>{heading}<div className="space-y-2" aria-busy="true"><Skeleton className="h-20" /><Skeleton className="h-20" /></div></>
  if (query.isError || !query.data) return <>{heading}<ErrorState title={SEND.heldError} message="Confira a conexão e tente de novo." onRetry={() => void query.refetch()} /></>
  const { items, canApprove, total, latestHeldAt } = query.data
  const refresh = () => client.invalidateQueries({ queryKey: getListChannelHeldStockQueryKey() })
  const approve = async (accountId: string, chosen: HeldDecisionItem[] | null) => {
    setBusy(true)
    setError(undefined)
    try {
      const done = await approveChannelHeldStock(accountId, chosen ? { items: chosen, all: false } : { items: null, all: true, heldUntil: latestHeldAt ?? null })
      notifySuccess(SEND.approved(done.count))
      setSelected(new Set())
      setNext(accountId)
      await refresh()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível aprovar. Tente de novo.')
      // Retenção nova ou valor mudado desde a lista aberta (409 held_changed): a lista recarrega para a pessoa conferir de novo.
      if (e instanceof ApiError && e.status === 409) await refresh()
    } finally {
      setBusy(false)
    }
  }
  const byAccount = new Map<string, HeldStockDto[]>()
  for (const item of items) byAccount.set(item.accountId, [...(byAccount.get(item.accountId) ?? []), item])
  return (
    <>
      {heading}
      {next ? (
        <p className="mb-3 text-sm" role="status">
          Aprovado. <Link to="/app/canais/anuncios" search={{ conta: next } as never} className="font-semibold text-primary hover:underline">{SEND.nextAfterApprove}</Link>
        </p>
      ) : null}
      {error ? <p role="alert" className="mb-3 text-sm text-crit-ink">{error}</p> : null}
      {total === 0 ? (
        <EmptyState title={SEND.heldEmpty} action={<Link to="/app/canais/visao-geral" className={secondary}>Voltar à visão geral</Link>} />
      ) : (
        <div className="space-y-6">
          {!canApprove ? <p className="text-sm text-muted-foreground">{SEND.heldWaiting}.</p> : null}
          {[...byAccount.entries()].map(([accountId, rows]) => {
            const picked = rows.filter((r) => selected.has(r.linkId)).map((r) => heldItem(r))
            return (
              <section key={accountId} aria-label={rows[0]?.accountName} className="space-y-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h2 className="inline-flex items-center font-semibold">{rows[0]?.accountName}<Dica nome="Retido" texto={SEND_DICAS.retido} /></h2>
                  {canApprove ? (
                    <div className="flex flex-wrap gap-2">
                      {picked.length > 0 ? <button type="button" className={secondary} disabled={busy} onClick={() => void approve(accountId, picked)}>{`Aprovar selecionados (${picked.length})`}</button> : null}
                      <button type="button" className={primary} disabled={busy} onClick={() => void approve(accountId, null)}>{SEND.approveAll(rows.length)}</button>
                    </div>
                  ) : null}
                </div>
                <ul className="space-y-2">
                  {rows.map((row) => (
                    <HeldRow key={row.linkId} row={row} canApprove={canApprove} busy={busy} checked={selected.has(row.linkId)}
                      onCheck={(on) => setSelected((s) => { const copy = new Set(s); if (on) copy.add(row.linkId); else copy.delete(row.linkId); return copy })}
                      onApprove={() => void approve(accountId, [heldItem(row)])}
                      onDiscarded={() => void refresh()}
                      onError={(message) => { setError(message); void refresh() }} />
                  ))}
                </ul>
              </section>
            )
          })}
        </div>
      )}
      <div className="mt-8"><HeldPricesSection /></div>
    </>
  )
}

function HeldRow({ row, canApprove, busy, checked, onCheck, onApprove, onDiscarded, onError }: {
  row: HeldStockDto; canApprove: boolean; busy: boolean; checked: boolean; onCheck: (on: boolean) => void; onApprove: () => void; onDiscarded: () => void
  onError: (message: string) => void
}) {
  const title = row.variation ? `${row.title} · ${row.variation}` : row.title
  return (
    <li className="grid gap-2 rounded-md border border-border border-l-4 border-l-warn bg-card p-3 text-sm md:grid-cols-[auto_1fr_auto_auto_auto_auto] md:items-center md:gap-4">
      {canApprove ? (
        <input type="checkbox" className="size-5" aria-label={`Selecionar ${title}`} checked={checked} onChange={(e) => onCheck(e.target.checked)} />
      ) : <span className="hidden md:block" />}
      <div className="min-w-0">
        <Link to="/app/canais/anuncios/$id" params={{ id: row.listingId }} search={{ conta: row.accountId } as never} className="font-semibold text-primary hover:underline">{title}</Link>
        <p className="text-xs text-muted-foreground"><span className="tabular-nums">{row.externalId}</span> · {row.causeLabel}</p>
      </div>
      <p><span className="text-muted-foreground md:hidden">No canal </span><span className="tabular-nums">{n(row.channelQuantity)}</span></p>
      <p><span className="text-muted-foreground md:hidden">Seria publicado </span><span className="font-semibold tabular-nums">{n(row.target)}</span>
        <span className="ml-1 text-xs tabular-nums text-muted-foreground">({signedDifference(row.difference)})</span></p>
      {canApprove ? (
        <>
          <button type="button" className={primary} disabled={busy} onClick={onApprove}>{SEND.approve}</button>
          <ConfirmDialog verb={SEND.discard} done={SEND.discarded} title="Descartar o envio retido" description={SEND.discardConfirm}
            trigger={<button type="button" className={secondary} disabled={busy}>{SEND.discard}</button>}
            onConfirm={async () => {
              try {
                await discardChannelHeldStock(row.accountId, { items: [heldItem(row)], all: false })
                onDiscarded()
              } catch (e) {
                if (e instanceof ApiError && e.status === 409) onError(e.message)
                else throw e
              }
            }} />
        </>
      ) : <p className="text-xs text-muted-foreground md:col-span-2">{SEND.heldWaiting}</p>}
    </li>
  )
}

/**
 * Cartão "Retidos (N)" e o tempo do envio de estoque na visão geral (MKT-00g2 CA 8 e 21): "Conferir" para quem aprova; os demais leem "Aguarda aprovação de quem
 * administra". Sem conta com "Enviar estoque" ligada, o cartão não aparece.
 */
export function StockSendCard() {
  const query = useGetChannelStockSendSummary()
  if (query.isPending) return <Skeleton className="mb-4 h-20" />
  if (query.isError || !query.data) {
    return <ErrorState className="mb-4" title="Não foi possível carregar o envio de estoque" message="Tente de novo em instantes." onRetry={() => void query.refetch()} />
  }
  const { held, canApprove, accounts } = query.data
  if (accounts.length === 0) return null
  return (
    <section aria-label="Envio de estoque" className={`mb-4 space-y-2 rounded-md border border-border bg-card p-3 ${held > 0 ? 'border-l-4 border-l-warn' : ''}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="inline-flex items-center font-semibold">{SEND.heldTitle} (<span className="tabular-nums">{held}</span>)<Dica nome="Retido" texto={SEND_DICAS.retido} /></h2>
        {held > 0 ? (canApprove
          ? <Link to="/app/canais/retidos" className={primary}>{SEND.check}</Link>
          : <span className="text-sm text-muted-foreground">{SEND.heldWaiting}</span>) : null}
      </div>
      {held === 0 ? <p className="text-sm text-muted-foreground">{SEND.heldEmpty}</p> : null}
      <ul className="space-y-1 text-sm">
        {accounts.map((a) => (
          <li key={a.accountId} className="flex flex-wrap gap-x-2">
            <span className="font-semibold">{a.name}</span>
            <span className={a.late ? 'text-warn-ink' : 'text-muted-foreground'}>{a.late ? SEND.late : latencyPhrase(a.latencySeconds) ?? 'Nenhum envio de estoque na última hora'}</span>
          </li>
        ))}
      </ul>
    </section>
  )
}
