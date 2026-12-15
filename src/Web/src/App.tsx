import { RouterProvider } from '@tanstack/react-router'
import { useGetTenantPublicContext } from '@/api/generated/bemaqui'
import { DemoBanner } from '@/components/ui/demo-banner'
import { TenantSandboxBanner } from '@/components/ui/sandbox-banner'
import { NavigationProvider } from '@/navigation/NavigationProvider'
import { router } from './router'

export function App({ appRouter = router }: { appRouter?: typeof router }) {
  // Nome do tenant pela rota pública de contexto (ADR 0009): marca na topbar e no título das telas.
  // Na plataforma não há tenant: a marca é a do BemAqui (FND-13).
  const platform = window.location.pathname.startsWith('/plataforma')
  const tenant = useGetTenantPublicContext({ query: { retry: false, staleTime: Infinity, enabled: !platform } })
  return (
    <NavigationProvider tenantName={platform ? 'BemAqui Plataforma' : (tenant.data?.name ?? 'Empresa')} tenantLogo={platform ? null : tenant.data?.logoUrl}
      sandbox={!platform && tenant.data?.sandbox === true}>
      {/* INT-12a CA 18: faixa da empresa de teste em todas as telas (login, backoffice, operador, TV, portal). */}
      {platform ? null : <TenantSandboxBanner />}
      {/* DEMO-02 CA 12: faixa do ambiente de demonstração, também em todas as telas, pelo mesmo contexto público. */}
      {platform ? null : <DemoBanner role={tenant.data?.demo} />}
      <RouterProvider router={appRouter} />
    </NavigationProvider>
  )
}
