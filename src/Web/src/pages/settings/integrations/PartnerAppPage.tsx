import { Link, useParams, useSearch } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { disconnectPartnerApp, getGetPartnerAppQueryKey, getListConnectedAppsQueryKey, startConectaConnection, useGetPartnerApp } from '@/api/generated/bemaqui'
import type { AppScopeView, PartnerAppPage as PartnerAppView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState, ErrorState, InlineError, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { UrlTabs } from '@/components/ui/url-tabs'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { ModuleNotReleased } from '@/pages/ModulePage'
import { PageHeading } from '@/shell/PageHeading'
import { isTestApp, TEST_CONNECTION_TEXT, useSandbox } from '@/lib/sandbox'
import { AppLogo } from './AppLogo'
import { browser, normalizePairing } from './conecta'
import { IntegrationsNav } from './IntegrationsNav'
import { PartnerAccountMapTab } from './PartnerAccountMapTab'
import { PartnerHealthTab } from './PartnerHealthTab'
import { PartnerLimitsTab } from './PartnerLimitsTab'
import { LIMITS_TAB } from './partner-limits'
import { useMapAccess } from './partner-account-map'
import { SentEventsTab } from './OutboundWebhooks'
import {
  appCardState,
  FINISHING_INTERVAL_MS,
  FINISHING_MAX_TRIES,
  lastUseText,
  ONLY_OWNER_TEXT,
  PARTNER_APPS_MODULE,
  PARTNER_CLIENT_ID_PATTERN,
  partnerGainText,
  returnedFromApp,
  situationText,
  useCanManagePartners,
} from './partner-app'

const primary = 'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * Configurações → Integrações → Aplicativos → {aplicativo} (INT-06b CA 7 a 18): um aplicativo parceiro. Visão geral (situação, o que ele pode pedir, conectar e
 * desconectar), Eventos enviados (os avisos do ERP a ele), Saúde (INT-15) e Mapa de contas (INT-13). Nada é calculado aqui: o servidor já separa o que seria concedido do que ficaria de fora.
 */
export function PartnerAppPage() {
  const { clientId } = useParams({ strict: false }) as { clientId: string }
  // O router regrava ?conectado=1 como ?conectado="1"; vale o valor já validado pela rota, com a URL crua como reserva.
  const routeSearch = useSearch({ strict: false }) as { conectado?: string }
  const [returned] = useState(() => routeSearch.conectado === '1' || returnedFromApp(browser.search()))
  const [gaveUp, setGaveUp] = useState(false)
  const validId = PARTNER_CLIENT_ID_PATTERN.test(clientId ?? '')
  const query = useGetPartnerApp(clientId, {
    query: {
      retry: false,
      enabled: validId,
      // Volta do aplicativo (CA 12): a troca do código pode demorar um instante; consulta a cada 2 s, até 5 vezes (10 s no total).
      refetchInterval: (q) => (returned && !gaveUp && (q.state.data as PartnerAppView | undefined)?.connection?.status !== 'Active' ? FINISHING_INTERVAL_MS : false),
    },
  })
  useEffect(() => {
    if (!returned) return
    const timer = window.setTimeout(() => setGaveUp(true), FINISHING_INTERVAL_MS * FINISHING_MAX_TRIES)
    return () => window.clearTimeout(timer)
  }, [returned])

  if (query.error instanceof ApiError && query.error.code === 'module_not_released') return <ModuleNotReleased module={PARTNER_APPS_MODULE} />
  const notFound = !validId || (query.error instanceof ApiError && query.error.status === 404)
  const page = query.data

  return (
    <>
      <PageHeading title={page?.name ?? 'Aplicativo'} description={page?.description || undefined} />
      <Crumbs name={page?.name} />
      <IntegrationsNav />
      {validId && query.isPending ? (
        <div className="space-y-3" aria-busy="true">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-20" />)}</div>
      ) : notFound ? (
        <EmptyState title="Aplicativo não encontrado." description="Ele pode ter sido retirado da sua empresa." action={<Link to="/app/configuracoes/integracoes/aplicativos" className={secondary + ' inline-flex items-center'}>Ver aplicativos</Link>} />
      ) : query.isError || !page ? (
        <ErrorState title="Não foi possível carregar o aplicativo." onRetry={() => void query.refetch()} />
      ) : (
        <PartnerAppBody page={page} returned={returned} gaveUp={gaveUp} />
      )}
    </>
  )
}

function Crumbs({ name }: { name?: string }) {
  return (
    <nav aria-label="Caminho" className="mb-3 text-sm text-muted-foreground">
      Configurações › Integrações › <Link to="/app/configuracoes/integracoes/aplicativos" className="underline">Aplicativos</Link>{name ? ` › ${name}` : ''}
    </nav>
  )
}

function PartnerAppBody({ page, returned, gaveUp }: { page: PartnerAppView; returned: boolean; gaveUp: boolean }) {
  const client = useQueryClient()
  const canManage = useCanManagePartners()
  const mapAccess = useMapAccess()
  const [startError, setStartError] = useState<string>()
  const [pairing, setPairing] = useState('')
  const connection = page.connection ?? null
  const state = appCardState({ appStatus: page.appStatus, connection }, page.name)
  const active = connection?.status === 'Active'
  const situation = situationText({ appStatus: page.appStatus, connection }, page.name)
  const gain = active ? partnerGainText(page.name, connection?.canGain) : null
  const lastUse = lastUseText(connection?.lastUsedAt)
  const suspendedByPlatform = page.appStatus === 'Suspended'
  // INT-12a CA 19: aplicativo ainda não homologado, numa empresa de teste.
  const testConnection = useSandbox() && isTestApp(page.appStatus)
  const normalized = normalizePairing(pairing)
  const notReady = !page.configured
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetPartnerAppQueryKey(page.clientId) })
    await client.invalidateQueries({ queryKey: getListConnectedAppsQueryKey() })
  }

  const start = async (code: string | null) => {
    const result = await startConectaConnection({ pairingCode: code, clientId: page.clientId })
    browser.assign(result.redirectUrl)
  }
  const reauthorize = async () => {
    setStartError(undefined)
    try {
      await start(null)
    } catch (e) {
      setStartError(e instanceof ApiError ? e.message : 'Não foi possível começar a conexão. Tente de novo.')
    }
  }

  const connectButton = (
    <ConfirmDialog
      verb="Conectar"
      done={`Abrindo o ${page.name}`}
      title={`Conectar ao ${page.name}`}
      description={`Você vai confirmar no ${page.name} e depois voltar ao ERP.`}
      onOpen={() => setPairing('')}
      preconditions={page.requiresPairing ? [{ ok: normalized !== null, text: 'Informe o código de pareamento: 8 letras e números, como ABCD-2345.' }] : []}
      onConfirm={() => start(page.requiresPairing ? normalized : null)}
      trigger={<button type="button" disabled={notReady || !canManage || suspendedByPlatform} title={!canManage ? ONLY_OWNER_TEXT : undefined} className={primary}>Conectar</button>}
    >
      {page.requiresPairing ? (
        <div className="space-y-1">
          <label htmlFor="partner-pareamento" className="text-sm font-semibold">Código de pareamento</label>
          <input
            id="partner-pareamento"
            value={pairing}
            onChange={(e) => setPairing(e.target.value)}
            placeholder="ABCD-2345"
            autoComplete="off"
            autoCapitalize="characters"
            maxLength={9}
            className="min-h-11 w-full rounded-md border border-input bg-background px-3 py-2 font-mono text-sm uppercase tabular-nums"
          />
        </div>
      ) : null}
    </ConfirmDialog>
  )

  const reauthorizeButton = (label: string) => (
    <button type="button" onClick={() => void reauthorize()} disabled={notReady || !canManage || suspendedByPlatform} title={!canManage ? ONLY_OWNER_TEXT : undefined} className={primary}>{label}</button>
  )

  const disconnectButton = connection ? (
    <ConfirmDialog
      verb="Desconectar"
      done="Desconectado"
      destructive
      title={`Desconectar o ${page.name}?`}
      description={`O ${page.name} para de ler e enviar dados agora. O que já foi criado continua no ERP.`}
      onConfirm={async () => {
        await disconnectPartnerApp(page.clientId)
        await refresh()
      }}
      trigger={<button type="button" disabled={!canManage} title={!canManage ? ONLY_OWNER_TEXT : undefined} className={secondary}>Desconectar</button>}
    />
  ) : null

  const showConnect = !suspendedByPlatform && (state.action === 'connect' || state.action === 'reconnect')
  const scopes: readonly AppScopeView[] = connection && connection.status !== 'Revoked' ? connection.scopes : page.allowedScopes

  const overview = (
    <div className="max-w-3xl space-y-4">
      {returned ? <ReturnBanner page={page} active={active} gaveUp={gaveUp} /> : null}

      <section aria-labelledby="app-situacao" className={'rounded-md border border-border bg-card p-4 ' + (state.band === 'crit' ? 'border-l-4 border-l-crit' : state.band === 'warn' ? 'border-l-4 border-l-warn' : '')}>
        <div className="flex flex-wrap items-center gap-2">
          <AppLogo clientId={page.clientId} name={page.name} hasLogo={page.hasLogo} partner size="lg" />
          <h2 id="app-situacao" className="text-base font-semibold">Situação</h2>
          <StatusChip tone={state.tone}>{state.chip}</StatusChip>
          {testConnection ? <StatusChip tone="warn">Em teste</StatusChip> : null}
        </div>
        {testConnection ? <p role="note" className="mt-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">{TEST_CONNECTION_TEXT}</p> : null}
        {situation ? <p className="mt-2 text-sm text-muted-foreground">{situation}</p> : null}
        {connection && active ? (
          <p className="mt-2 text-sm text-muted-foreground">
            Conectado em <span className="tabular-nums">{formatDateTime(connection.connectedAt)}</span>
            {connection.grantorName ? ` por ${connection.grantorName}` : ''}. Autorização vale até <span className="tabular-nums">{formatDateTime(connection.reconsentDueAt)}</span>.
          </p>
        ) : null}
        {!connection && !suspendedByPlatform ? <p className="mt-2 text-sm text-muted-foreground">O {page.name} ainda não está ligado a este ERP. Ao conectar, você confirma o que ele poderá fazer.</p> : null}
        {lastUse ? <p className="mt-1 text-sm tabular-nums text-muted-foreground">{lastUse}</p> : null}
        {notReady ? <p className="mt-2 text-sm text-muted-foreground">Este aplicativo ainda não está pronto para conectar. Fale com o suporte do BemAqui.</p> : null}
        <div className="mt-3 flex flex-wrap items-center gap-2">
          {showConnect ? connectButton : null}
          {!suspendedByPlatform && state.action === 'reauthorize' ? reauthorizeButton('Autorizar de novo') : null}
          {(active || state.action === 'reauthorize' || (suspendedByPlatform && connection && connection.status !== 'Revoked')) && disconnectButton}
        </div>
        {!canManage ? <p className="mt-2 text-sm text-muted-foreground">{ONLY_OWNER_TEXT}</p> : null}
        <InlineError id="app-erro" message={startError} />
      </section>

      {gain ? (
        <section aria-labelledby="app-ganhar" className="rounded-md border border-border border-l-4 border-l-info bg-card p-4">
          <div className="flex items-center gap-2">
            <h2 id="app-ganhar" className="text-base font-semibold">{gain}</h2>
            <Dica texto={`O que o ${page.name} pode fazer segue o que você pode fazer no ERP. Autorize de novo para incluir o que mudou.`} />
          </div>
          <div className="mt-3">{reauthorizeButton('Autorizar de novo')}</div>
        </section>
      ) : null}

      <section aria-labelledby="app-pode" className="rounded-md border border-border bg-card p-4">
        <div className="flex items-center gap-2">
          <h2 id="app-pode" className="text-base font-semibold">{connection && connection.status !== 'Revoked' ? `O que o ${page.name} pode fazer` : `O que o ${page.name} pode pedir`}</h2>
          <Dica texto={`O ${page.name} só faz o que você também pode fazer no ERP. Se a sua permissão mudar, o que ele pode fazer muda junto, na hora.`} />
        </div>
        <ul className="mt-2 list-disc space-y-1 pl-5 text-sm">
          {scopes.map((s) => <li key={s.scope}>{s.text}</li>)}
        </ul>
        {!connection || connection.status === 'Revoked' ? <p className="mt-2 text-sm text-muted-foreground">Você confirma a lista final na hora de autorizar.</p> : null}
        {page.notHeld.length > 0 && (!connection || connection.status === 'Revoked') ? (
          <div className="mt-3">
            <div className="flex items-center gap-2">
              <h3 className="text-sm font-semibold">Não será concedido</h3>
              <Dica texto="Não será concedido porque a empresa não tem o módulo ou você não tem esse acesso." />
            </div>
            <ul className="mt-1 list-disc space-y-1 pl-5 text-sm text-muted-foreground">
              {page.notHeld.map((s) => <li key={s.scope}>{s.text}</li>)}
            </ul>
          </div>
        ) : null}
        <p className="mt-2 text-sm text-muted-foreground">Você pode desconectar quando quiser.</p>
      </section>

      <details className="rounded-md border border-border bg-card p-4">
        <summary className="cursor-pointer text-sm font-semibold">Para desenvolvedores</summary>
        <dl className="mt-3 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
          <dt className="text-muted-foreground">Autorização</dt>
          <dd>OAuth 2.0 com PKCE (S256), código de uso único</dd>
          <dt className="text-muted-foreground">API do aplicativo</dt>
          <dd className="break-all font-mono">/api/v1/integration/*</dd>
          {connection ? (
            <>
              <dt className="text-muted-foreground">Conexão</dt>
              <dd className="break-all font-mono">{connection.id}</dd>
              <dt className="text-muted-foreground">Nova autorização até</dt>
              <dd className="tabular-nums">{formatDateTime(connection.reconsentDueAt)}</dd>
              <dt className="text-muted-foreground">Escopos</dt>
              <dd className="break-all font-mono">{connection.scopes.map((s) => s.scope).join(' ')}</dd>
            </>
          ) : null}
        </dl>
      </details>
    </div>
  )

  return (
    <UrlTabs
      label={`Aplicativo ${page.name}`}
      tabs={[
        { id: 'visao-geral', label: 'Visão geral', icon: null, content: overview },
        {
          id: 'eventos-enviados',
          label: 'Eventos enviados',
          icon: null,
          content: <SentEventsTab app={{ clientId: page.clientId, name: page.name, receivesEvents: page.receivesEvents, connectAction: active ? undefined : (showConnect ? connectButton : undefined) }} />,
        },
        // INT-15: saúde da integração (partner_apps.view; os valores só com finance.view, decididos no servidor).
        { id: 'saude', label: 'Saúde', icon: null, content: <PartnerHealthTab page={page} /> },
        // INT-18: teto de baixas automáticas (partner_apps.view; os valores só com finance.view, decididos no servidor).
        { id: LIMITS_TAB, label: 'Limites de baixa', icon: null, content: <PartnerLimitsTab clientId={page.clientId} /> },
        // INT-13: o mapa de contas precisa das duas visões, aplicativos parceiros e Financeiro.
        ...(mapAccess.canView ? [{ id: 'mapa-de-contas', label: 'Mapa de contas', icon: null, content: <PartnerAccountMapTab clientId={page.clientId} name={page.name} /> }] : []),
      ]}
    />
  )
}

/** Faixa da volta do aplicativo (CA 12): conectado, ainda finalizando ou não concluído. */
export function ReturnBanner({ page, active, gaveUp }: { page: PartnerAppView; active: boolean; gaveUp: boolean }) {
  if (active) {
    return (
      <section aria-live="polite" className="rounded-md border border-border border-l-4 border-l-ok bg-card p-4">
        <h2 className="text-base font-semibold">Conectado ao {page.name}. Ele já pode enviar e ler o que você autorizou.</h2>
        <Link to="/app/configuracoes/integracoes/aplicativos/$clientId" params={{ clientId: page.clientId }} search={{ aba: 'eventos-enviados' } as never} className={secondary + ' mt-3 inline-flex items-center'}>
          Ver eventos enviados
        </Link>
      </section>
    )
  }
  if (gaveUp) {
    return (
      <section role="alert" className="rounded-md border border-border border-l-4 border-l-warn bg-card p-4">
        <h2 className="text-base font-semibold">A conexão com o {page.name} não foi concluída.</h2>
        <p className="mt-1 text-sm text-muted-foreground">Se você autorizou, atualize a página em instantes. Se não, conecte de novo.</p>
      </section>
    )
  }
  return (
    <section aria-live="polite" className="rounded-md border border-border border-l-4 border-l-info bg-card p-4">
      <h2 className="text-base font-semibold">Finalizando a conexão…</h2>
    </section>
  )
}
