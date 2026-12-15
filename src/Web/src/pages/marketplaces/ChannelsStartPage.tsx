import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useGetChannelAccount, useGetChannelLinkSummary, useGetChannelStockPreview, useListChannelAccounts } from '@/api/generated/bemaqui'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { ConnectAccountPanel } from './ConnectAccountPanel'
import { ACCOUNTS_ERROR } from './channels'
import { weightPhrase } from './links'
import { previewTotals, STOCK } from './stock'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'

/** Os passos seguintes chegam com as próximas etapas do módulo; aqui ficam visíveis, cinzas, para a pessoa saber o caminho. */
const LATER_STEPS = ['Importar pedidos', 'Enviar estoque', 'Enviar preço (opcional)'] as const

/**
 * Canais de venda → Primeiros passos (MKT-00b1 CA 21, telas §3): nasce com o passo 1, "Conectar a conta", que fica pronto quando há uma conta "Conectada".
 * Os demais passos aparecem cinzas até existirem.
 */
export function ChannelsStartPage() {
  const query = useListChannelAccounts()
  const canConnect = useCan('marketplaces.create')
  const [open, setOpen] = useState(false)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10 w-1/2" /><Skeleton className="h-24" /><Skeleton className="h-12" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar os primeiros passos." message={ACCOUNTS_ERROR} onRetry={() => void query.refetch()} />
  const connected = query.data.some((a) => a.status === 'Connected' && a.channelReleased)
  const firstConnected = query.data.find((a) => a.status === 'Connected' && a.channelReleased)?.id
  return (
    <>
      <PageHeading title="Primeiros passos" description="O caminho para vender pelo marketplace com o estoque e os pedidos aqui. Nada é enviado ao canal antes de você ligar cada chave." />
      <ol className="space-y-3">
        <li className="rounded-md border border-border bg-card p-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <b className="font-semibold">1 Conectar a conta</b>
            {connected ? <StatusChip tone="ok">Pronto</StatusChip> : <StatusChip tone="info">A fazer</StatusChip>}
          </div>
          <p className="mt-1 text-sm text-muted-foreground">
            {connected
              ? 'Há conta conectada. Você pode conectar outra conta quando quiser.'
              : 'Você será levado ao canal para autorizar. Nada é alterado nos seus anúncios.'}
          </p>
          <div className="mt-3 flex flex-wrap gap-2">
            {canConnect ? <button type="button" className={primary} onClick={() => setOpen(true)}>Conectar conta</button>
              : <p className="text-sm text-muted-foreground">Peça a quem administra o sistema para conectar a conta.</p>}
            {connected ? <Link to="/app/canais/contas" className="inline-flex min-h-11 items-center text-sm font-semibold text-primary">Ver as contas</Link> : null}
          </div>
        </li>
        {connected ? <LinkStep /> : (
          <li aria-disabled="true" className="rounded-md border border-dashed border-border p-4 text-muted-foreground">
            <b className="font-semibold">2 Vincular os anúncios</b>
            <p className="mt-1 text-sm">Depois de conectar.</p>
          </li>
        )}
        {LATER_STEPS.map((step, i) => (connected && firstConnected && step === 'Enviar estoque' ? <StockStep key={step} number={i + 3} accountId={firstConnected} /> : (
          <li key={step} aria-disabled="true" className="rounded-md border border-dashed border-border p-4 text-muted-foreground">
            <b className="font-semibold">{i + 3} {step}</b>
            <p className="mt-1 text-sm">{connected ? 'Chega numa próxima etapa do módulo.' : 'Depois de conectar.'}</p>
          </li>
        )))}
      </ol>
      <ConnectAccountPanel open={open} onOpenChange={setOpen} />
    </>
  )
}

/** Botão "Conectar conta" das listas (só com `marketplaces.create`), com o painel. */
export function ConnectAccountButton() {
  const canConnect = useCan('marketplaces.create')
  const [open, setOpen] = useState(false)
  if (!canConnect) return null
  return (
    <>
      <button type="button" className={primary} onClick={() => setOpen(true)}>Conectar conta</button>
      <ConnectAccountPanel open={open} onOpenChange={setOpen} />
    </>
  )
}

/**
 * Passo 2, "Vincular os anúncios" (MKT-00e2 CA 17 e 22): as contagens das abas, o peso dos sem vínculo (quando há dado de venda) e o atalho para a aba que falta.
 * Pronto quando não há anúncio sem vínculo, sugestão nem vínculo com erro.
 */
function LinkStep() {
  const summary = useGetChannelLinkSummary()
  if (summary.isPending) return <li className="rounded-md border border-border bg-card p-4" aria-busy="true"><Skeleton className="h-6 w-1/2" /></li>
  if (summary.isError || !summary.data) {
    return (
      <li className="rounded-md border border-border bg-card p-4">
        <b className="font-semibold">2 Vincular os anúncios</b>
        <p className="mt-1 text-sm text-muted-foreground">Não foi possível carregar os vínculos. <button type="button" className="font-semibold text-primary" onClick={() => void summary.refetch()}>Tentar de novo</button></p>
      </li>
    )
  }
  const { counts, weight, suggestionsAccountId, unlinkedAccountId } = summary.data
  const pending = counts.unlinked + counts.suggested + counts.withIssue
  const phrase = weightPhrase(weight)
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <b className="font-semibold">2 Vincular os anúncios</b>
        {pending === 0 && counts.linked > 0 ? <StatusChip tone="ok">Pronto</StatusChip> : <StatusChip tone="info">A fazer</StatusChip>}
      </div>
      <p className="mt-1 text-sm text-muted-foreground">
        <span className="tabular-nums">{counts.unlinked}</span> sem vínculo · <span className="tabular-nums">{counts.suggested}</span> com sugestão · <span className="tabular-nums">{counts.linked}</span> vinculados · <span className="tabular-nums">{counts.withIssue}</span> com erro
      </p>
      {phrase ? <p className="mt-1 text-sm font-semibold">{phrase}</p> : null}
      <div className="mt-3 flex flex-wrap gap-2">
        {counts.suggested > 0 && suggestionsAccountId
          ? <Link to="/app/canais/anuncios" search={{ conta: suggestionsAccountId, vinculo: 'suggested' } as never} className={primary}>Ver sugestões</Link> : null}
        {counts.unlinked > 0 && unlinkedAccountId
          ? <Link to="/app/canais/anuncios" search={{ conta: unlinkedAccountId, vinculo: 'unlinked' } as never} className="inline-flex min-h-11 items-center text-sm font-semibold text-primary">Ver anúncios sem vínculo</Link> : null}
      </div>
    </li>
  )
}

/**
 * Passo "Enviar estoque" (MKT-00g1 CA 20): a situação da chave na primeira conta conectada e, com ela desligada, a simulação do que seria publicado, com a legenda
 * "Ainda não enviado ao canal". O atalho leva à aba Parâmetros da conta, onde a chave liga com a prévia.
 */
function StockStep({ number, accountId }: { number: number; accountId: string }) {
  const canEdit = useCan('marketplaces.edit')
  const account = useGetChannelAccount(accountId)
  const off = !!account.data && !account.data.publishStockEnabled
  const preview = useGetChannelStockPreview(accountId, { pageSize: 1 }, { query: { enabled: canEdit && off } })
  if (account.isPending) return <li className="rounded-md border border-border bg-card p-4" aria-busy="true"><Skeleton className="h-6 w-1/2" /></li>
  if (account.isError || !account.data) {
    return (
      <li className="rounded-md border border-border bg-card p-4">
        <b className="font-semibold">{number} {STOCK.publishStock}</b>
        <p className="mt-1 text-sm text-muted-foreground">{STOCK.error}. <button type="button" className="font-semibold text-primary" onClick={() => void account.refetch()}>{STOCK.retry}</button></p>
      </li>
    )
  }
  const on = account.data.publishStockEnabled
  const awaiting = !!account.data.publishStockAwaitingApproval
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <b className="font-semibold">{number} {STOCK.publishStock}</b>
        {on ? <StatusChip tone="ok">Pronto</StatusChip> : awaiting ? <StatusChip tone="warn">{STOCK.awaitingApproval}</StatusChip> : <StatusChip tone="info">A fazer</StatusChip>}
      </div>
      {on ? <p className="mt-1 text-sm text-muted-foreground">O estoque publicado desta conta vai ao canal.</p> : (
        <>
          {preview.data ? <p className="mt-1 text-sm">Seria publicado: <span className="tabular-nums">{previewTotals(preview.data.groups)}</span></p> : null}
          <p className="mt-1 text-xs font-semibold">{STOCK.notSentYet}</p>
        </>
      )}
      <div className="mt-3">
        <Link to="/app/canais/contas/$id" params={{ id: accountId }} search={{ aba: 'parametros' } as never} className={on ? 'inline-flex min-h-11 items-center text-sm font-semibold text-primary' : primary}>
          {on ? 'Ver a conta' : 'Ligar o envio de estoque'}
        </Link>
      </div>
    </li>
  )
}
