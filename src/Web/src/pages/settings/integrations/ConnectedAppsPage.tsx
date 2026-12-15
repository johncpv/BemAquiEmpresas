import { Link } from '@tanstack/react-router'
import { useListConnectedApps } from '@/api/generated/bemaqui'
import type { ConnectedAppListItem } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { isTestApp } from '@/lib/sandbox'
import { cn } from '@/lib/utils'
import { ModuleNotReleased } from '@/pages/ModulePage'
import { PageHeading } from '@/shell/PageHeading'
import { AppLogo } from './AppLogo'
import { CONECTA_MODULE } from './conecta'
import { IntegrationsNav } from './IntegrationsNav'
import { appCardState, lastUseText } from './partner-app'

const card = 'flex h-full min-h-11 gap-3 rounded-md border border-border bg-card p-4 hover:bg-muted focus-visible:outline-2 focus-visible:outline-ring'

/** Um cartão da lista (INT-06b CA 2 a 4): logo, nome, descrição curta, chip, linha de apoio e último uso. O cartão inteiro é o link. */
function AppCard({ app }: { app: ConnectedAppListItem }) {
  const partner = app.kind === 'partner'
  const state = appCardState(app, app.name)
  const lastUse = lastUseText(app.connection?.lastUsedAt)
  const content = (
    <>
      <AppLogo clientId={app.clientId} name={app.name} hasLogo={app.hasLogo} partner={partner} />
      <div className="min-w-0 flex-1 space-y-1">
        <h2 className="truncate text-base font-semibold">{app.name}</h2>
        {app.description ? <p className="line-clamp-2 text-sm text-muted-foreground">{app.description}</p> : null}
        <div className="flex flex-wrap gap-1 pt-1"><StatusChip tone={state.tone}>{state.chip}</StatusChip>{isTestApp(app.appStatus) ? <StatusChip tone="warn">Em teste</StatusChip> : null}</div>
        <p className="text-sm text-muted-foreground">{state.support}</p>
        {lastUse ? <p className="text-sm tabular-nums text-muted-foreground">{lastUse}</p> : null}
      </div>
    </>
  )
  const className = cn(card, state.band === 'crit' && 'border-l-4 border-l-crit', state.band === 'warn' && 'border-l-4 border-l-warn')
  return partner ? (
    <Link to="/app/configuracoes/integracoes/aplicativos/$clientId" params={{ clientId: app.clientId }} className={className}>{content}</Link>
  ) : (
    <Link to="/app/configuracoes/integracoes/conecta" className={className}>{content}</Link>
  )
}

/**
 * Configurações → Integrações → Aplicativos (INT-01 CA 20, INT-06b CA 1 a 6): um cartão por aplicativo que a pessoa pode ver, com ou sem conexão. A lista já vem
 * filtrada pelo servidor (liberação, situação e permissão); a tela só mostra. Sem aplicativo liberado, o vazio explica que a liberação é do BemAqui.
 */
export function ConnectedAppsPage() {
  const query = useListConnectedApps({ query: { retry: false } })
  if (query.error instanceof ApiError && query.error.code === 'module_not_released') return <ModuleNotReleased module={CONECTA_MODULE} />
  const items = query.data ?? []
  return (
    <>
      <PageHeading title="Aplicativos" description="Os aplicativos que podem usar o ERP em nome da empresa. Você decide quem conecta e pode desconectar quando quiser." />
      <IntegrationsNav />
      {query.isPending ? (
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3" aria-busy="true">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-36" />)}</div>
      ) : query.isError ? (
        <ErrorState title="Não foi possível carregar os aplicativos." onRetry={() => void query.refetch()} />
      ) : items.length === 0 ? (
        <EmptyState title="Nenhum aplicativo disponível para a sua empresa." description="Os aplicativos são liberados pelo BemAqui. Fale com o suporte para liberar um." />
      ) : (
        <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3" aria-label="Aplicativos">
          {items.map((app) => <li key={app.clientId}><AppCard app={app} /></li>)}
        </ul>
      )}
    </>
  )
}
