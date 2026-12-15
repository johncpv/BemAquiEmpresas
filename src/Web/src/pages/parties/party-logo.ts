import { useQuery } from '@tanstack/react-query'
import { getDownloadPartyLogoUrl } from '@/api/generated/bemaqui'
import { apiBlobUrl } from '@/api/http'

/** Imagem do logo do terceiro (só a limpa, pela rota do terceiro), como endereço local; o mesmo id nunca muda, então fica em cache na sessão. */
export function usePartyLogo(partyId: string, logoId?: string | null) {
  return useQuery({
    queryKey: ['party-logo', partyId, logoId],
    queryFn: () => apiBlobUrl(getDownloadPartyLogoUrl(partyId, logoId!)),
    enabled: !!logoId,
    staleTime: Infinity,
  })
}
