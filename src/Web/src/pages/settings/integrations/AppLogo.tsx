import { useQuery } from '@tanstack/react-query'
import { getGetPartnerAppLogoUrl } from '@/api/generated/bemaqui'
import { apiBlobUrl } from '@/api/http'
import { cn } from '@/lib/utils'
import { initialsOf } from './partner-app'

/**
 * Logo do aplicativo (INT-06b CA 5): lido pela rota autenticada do parceiro e mostrado como endereço local (blob:), nunca por URL externa em `src`. Sem logo
 * (ou se a rota recusar o tipo, ex.: SVG), as iniciais do nome sobre fundo de token. O Conecta não tem logo: iniciais.
 */
export function AppLogo({ clientId, name, hasLogo, partner, size = 'md' }: { clientId: string; name: string; hasLogo: boolean; partner: boolean; size?: 'md' | 'lg' }) {
  const logo = useQuery({
    queryKey: ['partner-app-logo', clientId],
    queryFn: () => apiBlobUrl(getGetPartnerAppLogoUrl(clientId)),
    enabled: partner && hasLogo,
    staleTime: 5 * 60_000,
    retry: false,
  })
  const box = size === 'lg' ? 'size-16 text-xl' : 'size-12 text-base'
  if (logo.data) return <img src={logo.data} alt="" className={cn('shrink-0 rounded-md border border-border bg-card object-contain', box)} />
  return (
    <span aria-hidden="true" className={cn('grid shrink-0 place-items-center rounded-md bg-muted font-semibold text-muted-foreground', box)}>
      {initialsOf(name)}
    </span>
  )
}
