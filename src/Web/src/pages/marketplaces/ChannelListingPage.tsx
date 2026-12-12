import { Link, useParams, useSearch } from '@tanstack/react-router'
import { useGetChannelListing } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { PageHeading } from '@/shell/PageHeading'
import { listingLook } from './listings'
import { PublishedPriceBlock } from './PublishedPrice'
import { PublishedStockBlock, StockHistory } from './PublishedStock'

/**
 * Canais de venda → detalhe do anúncio (MKT-00g1 CA 20): o anúncio como o canal mostra e o bloco "O que o canal enxerga", com a conta feita do estoque publicado
 * de cada variação. A conta vem na busca (`conta`); id de outra conta ou empresa responde 404 no servidor.
 */
export function ChannelListingPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const { conta } = useSearch({ strict: false }) as { conta?: string }
  const query = useGetChannelListing(conta ?? '', id, { query: { enabled: !!conta } })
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
  return (
    <>
      <PageHeading title={listing.title}
        description="Anúncio"
        meta={<span className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
          <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
          <span className="text-muted-foreground tabular-nums">{listing.externalId}</span>
          {listing.sellerSku ? <span className="text-muted-foreground">SKU {listing.sellerSku}</span> : null}
        </span>}
        actions={<Link to="/app/canais/anuncios" search={{ conta } as never} className="inline-flex min-h-11 items-center text-sm font-semibold text-primary">Voltar aos anúncios</Link>} />
      <div className="space-y-6">
        <PublishedStockBlock accountId={conta} listingId={listing.id} />
        <PublishedPriceBlock accountId={conta} listingId={listing.id} />
        <StockHistory accountId={conta} listingId={listing.id} />
      </div>
    </>
  )
}
