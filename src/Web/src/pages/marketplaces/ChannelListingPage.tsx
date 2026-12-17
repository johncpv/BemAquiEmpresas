import { Link, useParams, useSearch } from '@tanstack/react-router'
import { useGetChannelAccount, useGetChannelListing, useGetChannelListingPublishedStock } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { PageHeading } from '@/shell/PageHeading'
import { listingLook } from './listings'
import { needsOriginChoice, STOCK_ORIGIN } from './origin'
import { PublishedPriceBlock } from './PublishedPrice'
import { PublishedStockBlock, StockHistory } from './PublishedStock'
import { ListingAdoptionPanel } from './ListingAdoptionPanel'
import { ListingEditPanel } from './ListingEditPanel'
import { ListingSituationNotes, ListingStatusActions } from './ListingStatusActions'

/**
 * Canais de venda → detalhe do anúncio (MKT-00g1 CA 20): o anúncio como o canal mostra e o bloco "O que o canal enxerga", com a conta feita do estoque publicado
 * de cada variação. A conta vem na busca (`conta`); id de outra conta ou empresa responde 404 no servidor.
 */
export function ChannelListingPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const { conta } = useSearch({ strict: false }) as { conta?: string }
  const query = useGetChannelListing(conta ?? '', id, { query: { enabled: !!conta } })
  // MKT-01d: o nome do canal ("Abrir o anúncio no {canal}") e a origem do estoque da conta vêm da conta, nunca escritos na tela.
  const account = useGetChannelAccount(conta ?? '', { query: { enabled: !!conta } })
  // A mesma consulta do bloco do estoque (cache compartilhado): a faixa da origem só aparece quando o canal recusou o estoque por falta dela.
  const stock = useGetChannelListingPublishedStock(conta ?? '', id, { query: { enabled: !!conta } })
  if (!conta) return <ErrorState title="Anúncio não encontrado." message="Abra o anúncio pela lista de anúncios da conta." />
  if (query.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-10 w-2/3" /><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Anúncio não encontrado.' : 'Não foi possível carregar o anúncio.'}
      message={notFound ? 'Ele pode ter saído do canal. Volte à lista de anúncios.' : 'Tente de novo; se continuar, veja a Saúde da integração.'}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }
  const listing = query.data
  const { tone, label, Icon } = listingLook(listing.status)
  const channelName = account.data?.channelName
  const needsOrigin = needsOriginChoice(stock.data)
  return (
    <>
      <PageHeading title={listing.title}
        description="Anúncio"
        meta={<span className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
          <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{listing.statusLabel || label}</StatusChip>
          <span className="text-muted-foreground tabular-nums">{listing.externalId}</span>
          {listing.sellerSku ? <span className="text-muted-foreground">SKU {listing.sellerSku}</span> : null}
        </span>}
        actions={<Link to="/app/canais/anuncios" search={{ conta } as never} className="inline-flex min-h-11 items-center text-sm font-semibold text-primary">Voltar aos anúncios</Link>} />
      <div className="space-y-6">
        {/* MKT-06f: pausar, reativar e encerrar; o publicado pelo sistema mostra o que muda no canal, o importado diz onde editar. */}
        <div className="space-y-1"><ListingSituationNotes listing={listing} /><ListingStatusActions accountId={conta} listing={listing} /></div>
        {/* MKT-06i: o importado vinculado pode ser adotado (a ficha nasce do que o canal mostra; nada muda no canal). */}
        <ListingAdoptionPanel accountId={conta} listingId={listing.id} />
        <ListingEditPanel accountId={conta} listingId={listing.id} channelName={channelName} />
        {needsOrigin && channelName ? (
          <p className="flex flex-wrap items-center gap-2 text-sm">
            <span>{STOCK_ORIGIN.empty}</span>
            <Link to="/app/canais/contas/$id" params={{ id: conta }} search={{ aba: 'parametros' }} className="inline-flex min-h-11 items-center font-semibold text-primary">{STOCK_ORIGIN.chooseOrigin}</Link>
          </p>
        ) : null}
        <PublishedStockBlock accountId={conta} listingId={listing.id} />
        <PublishedPriceBlock accountId={conta} listingId={listing.id} channelUrl={listing.url} channelName={channelName} />
        <StockHistory accountId={conta} listingId={listing.id} />
      </div>
    </>
  )
}
