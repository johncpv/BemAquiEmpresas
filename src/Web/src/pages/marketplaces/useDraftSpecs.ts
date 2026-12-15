import { useGetChannelListingDraftSpecs } from '@/api/generated/bemaqui'
import type { ListingDraftSpecsDto } from '@/api/generated/model'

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
