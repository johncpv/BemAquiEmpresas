import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { AuthorizeInspection, ConnectedAppListItem, PartnerAppPage as PartnerAppView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { OAuthAuthorizePage } from '@/auth/OAuthAuthorizePage'
import type { NavModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { browser } from './conecta'
import { ConnectedAppsPage } from './ConnectedAppsPage'
import { appCardState, initialsOf, lastUseText, ONLY_OWNER_TEXT, partnerGainText, returnedFromApp, situationText } from './partner-app'
import { PartnerAppPage, ReturnBanner } from './PartnerAppPage'

// A rota entrega o clientId; o roteador de memória dos testes não tem parâmetros, então o teste o informa.
const route = vi.hoisted(() => ({ clientId: 'exemplo' as string }))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useParams: () => ({ clientId: route.clientId }),
}))

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  inspectOAuthAuthorize: vi.fn(),
  consentOAuthAuthorize: vi.fn(),
  denyOAuthAuthorize: vi.fn(),
  startConectaConnection: vi.fn(),
  disconnectPartnerApp: vi.fn(),
  useListConnectedApps: vi.fn(),
  useGetPartnerApp: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))

const module = (code: string, actions: string[]) =>
  ({ code, name: code, area: 'Sistema', released: true, enabled: true, actions, slug: code, aliases: [], path: '/', icon: () => null, tabs: [], locked: false }) as unknown as NavModule

const owner: NavigationValue = {
  areas: [], all: [module('settings', ['view', 'edit']), module('partner_apps', ['view', 'edit'])], tenantName: 'Empresa A', status: 'ready', isOwner: true,
  retry: () => undefined, vocabulary: {}, areaLabels: {},
}
const viewer: NavigationValue = { ...owner, all: [module('settings', ['view']), module('partner_apps', ['view'])], isOwner: false }

function renderPage(ui: () => ReactNode, navigation = owner) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider>
        <NavigationContext.Provider value={navigation}>{ui()}</NavigationContext.Provider>
      </ThemeProvider>
    </QueryClientProvider>
  ))
}

const connection = (over: Record<string, unknown> = {}) => ({
  id: 'c1', status: 'Active', reason: 'None', statusText: 'Conectado', reasonText: '', accountLabel: null, grantorUserId: 'u1', grantorName: 'Paula Lima',
  connectedAt: '2026-11-28T10:00:00Z', reconsentDueAt: '2027-11-28T10:00:00Z', lastUsedAt: null, revokedAt: null,
  scopes: [{ scope: 'finance.view', text: 'Ver cobranças' }], ...over,
})

const partnerPage = (over: Partial<PartnerAppView> = {}): PartnerAppView => ({
  clientId: 'exemplo', name: 'Aplicativo Exemplo', description: 'Faz o que o exemplo faz.', hasLogo: false, appStatus: 'Homologated', configured: true,
  requiresPairing: false, receivesEvents: true, allowedScopes: [{ scope: 'finance.view', text: 'Ver cobranças' }], notHeld: [{ scope: 'sales.view', text: 'Ver pedidos de venda' }],
  connection: null, ...over,
}) as PartnerAppView

const usePage = (value: Partial<ReturnType<typeof api.useGetPartnerApp>>) =>
  vi.mocked(api.useGetPartnerApp).mockReturnValue({ isPending: false, isError: false, refetch: vi.fn(), ...value } as unknown as ReturnType<typeof api.useGetPartnerApp>)

const useList = (value: Partial<ReturnType<typeof api.useListConnectedApps>>) =>
  vi.mocked(api.useListConnectedApps).mockReturnValue({ isPending: false, isError: false, refetch: vi.fn(), ...value } as unknown as ReturnType<typeof api.useListConnectedApps>)

describe('regras da lista e da página de aplicativos (INT-06b CA 4 e 14)', () => {
  it('chip, tom, faixa e ação de cada situação', () => {
    expect(appCardState({ appStatus: 'Homologated' }, 'X')).toMatchObject({ chip: 'Não conectado', band: null, action: 'connect' })
    expect(appCardState({ appStatus: 'Homologated', connection: connection() as never }, 'X')).toMatchObject({ chip: 'Conectado', tone: 'ok', action: 'disconnect' })
    expect(appCardState({ appStatus: 'Homologated', connection: connection({ status: 'Suspended', reason: 'GrantorInactive' }) as never }, 'X')).toMatchObject({
      chip: 'Precisa autorizar de novo', band: 'warn', action: 'reauthorize', support: 'Quem autorizou perdeu o acesso.',
    })
    expect(appCardState({ appStatus: 'Homologated', connection: connection({ status: 'Revoked', reason: 'CredentialReuse' }) as never }, 'X')).toMatchObject({
      chip: 'Desconectado por segurança', band: 'crit', action: 'reconnect',
    })
    expect(appCardState({ appStatus: 'Suspended', connection: connection() as never }, 'X')).toMatchObject({ chip: 'Suspenso pelo BemAqui', band: 'crit', action: 'disconnect' })
    expect(appCardState({ appStatus: 'Suspended' }, 'X')).toMatchObject({ chip: 'Suspenso pelo BemAqui', action: 'none' })
    // INT-11 CA 18: o BemAqui retirou o aplicativo; liberado de novo, a conexão antiga não volta: Não conectado e Conectar.
    expect(appCardState({ appStatus: 'Homologated', connection: connection({ status: 'Revoked', reason: 'ReleaseWithdrawn' }) as never }, 'X')).toMatchObject({
      chip: 'Não conectado', tone: 'neutral', band: null, action: 'connect',
    })
    expect(appCardState({ appStatus: 'Homologated', connection: connection({ canGain: [{ text: 'A' }] }) as never }, 'X').support).toBe('Há acessos novos para autorizar.')
  })

  it('textos de apoio', () => {
    expect(partnerGainText('Exemplo', [{ text: 'A' }, { text: 'B' }])).toBe('O Exemplo pode ganhar: A · B')
    expect(partnerGainText('Exemplo', [])).toBeNull()
    expect(returnedFromApp('?conectado=1')).toBe(true)
    expect(returnedFromApp('?conectado=%221%22')).toBe(true)
    expect(returnedFromApp('')).toBe(false)
    expect(initialsOf('Aplicativo Exemplo')).toBe('AE')
    expect(lastUseText(null)).toBeNull()
    expect(situationText({ appStatus: 'Homologated' }, 'Exemplo')).toBeNull()
    expect(situationText({ appStatus: 'Suspended' }, 'Exemplo')).toContain('Fale com o suporte do BemAqui')
  })
})

describe('Lista Configurações → Integrações → Aplicativos (INT-06b CA 1 a 6)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    route.clientId = 'exemplo'
  })

  const item = (over: Partial<ConnectedAppListItem> = {}): ConnectedAppListItem => ({
    clientId: 'exemplo', name: 'Aplicativo Exemplo', connection: null, kind: 'partner', description: 'Faz o que o exemplo faz.', hasLogo: false, appStatus: 'Homologated', path: '/x', ...over,
  }) as ConnectedAppListItem

  it('carregando mostra esqueletos; vazio explica que a liberação é do BemAqui; erro tem "Tentar de novo"', async () => {
    useList({ isPending: true, data: undefined })
    const first = renderPage(() => <ConnectedAppsPage />)
    await waitFor(() => expect(document.querySelector('[aria-busy="true"]')).toBeTruthy())
    first.unmount()

    useList({ data: [] })
    const second = renderPage(() => <ConnectedAppsPage />)
    expect(await screen.findByText('Nenhum aplicativo disponível para a sua empresa.')).toBeTruthy()
    second.unmount()

    useList({ isError: true, data: undefined })
    renderPage(() => <ConnectedAppsPage />)
    expect(await screen.findByText('Não foi possível carregar os aplicativos.')).toBeTruthy()
    expect(screen.getByRole('button', { name: /Tentar de novo/ })).toBeTruthy()
  })

  it('o Conecta e o parceiro viram cartões que levam cada um à sua página', async () => {
    useList({ data: [item({ clientId: 'conecta', name: 'Conecta', kind: 'first_party', description: 'WhatsApp.' }), item({ connection: connection() as never })] })
    renderPage(() => <ConnectedAppsPage />)
    const links = await screen.findAllByRole('link', { name: /Conecta|Aplicativo Exemplo/ })
    const hrefs = links.map((l) => l.getAttribute('href'))
    expect(hrefs).toContain('/app/configuracoes/integracoes/conecta')
    expect(hrefs).toContain('/app/configuracoes/integracoes/aplicativos/exemplo')
    expect(screen.getByText('Conectado')).toBeTruthy()
  })
})

describe('Página do aplicativo parceiro (INT-06b CA 7 a 16)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    route.clientId = 'exemplo'
  })

  it('não conectado: o que ele pode pedir, o que não será concedido e "Conectar" com a volta pelo aplicativo', async () => {
    usePage({ data: partnerPage() })
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.startConectaConnection).mockResolvedValue({ redirectUrl: 'https://exemplo.test/conectar' })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('O que o Aplicativo Exemplo pode pedir')).toBeTruthy()
    expect(screen.getByText('Ver cobranças')).toBeTruthy()
    expect(screen.getByText('Não será concedido')).toBeTruthy()
    expect(screen.getByText('Você confirma a lista final na hora de autorizar.')).toBeTruthy()
    expect(screen.queryByLabelText('Código de pareamento')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Conectar' }))
    expect(await screen.findByText('Você vai confirmar no Aplicativo Exemplo e depois voltar ao ERP.')).toBeTruthy()
    expect(screen.queryByLabelText('Código de pareamento')).toBeNull()
    fireEvent.click(screen.getAllByRole('button', { name: 'Conectar' }).at(-1)!)
    await waitFor(() => expect(api.startConectaConnection).toHaveBeenCalledWith({ pairingCode: null, clientId: 'exemplo' }))
    await waitFor(() => expect(assign).toHaveBeenCalledWith('https://exemplo.test/conectar'))
  })

  it('o campo do código de pareamento só aparece quando o aplicativo exige', async () => {
    usePage({ data: partnerPage({ requiresPairing: true }) })
    vi.spyOn(browser, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.startConectaConnection).mockResolvedValue({ redirectUrl: 'https://exemplo.test/conectar' })
    renderPage(() => <PartnerAppPage />)
    fireEvent.click(await screen.findByRole('button', { name: 'Conectar' }))
    const confirm = () => screen.getAllByRole('button', { name: 'Conectar' }).at(-1)! as HTMLButtonElement
    expect(confirm().disabled).toBe(true)
    fireEvent.change(screen.getByLabelText('Código de pareamento'), { target: { value: 'abcd2345' } })
    await waitFor(() => expect(confirm().disabled).toBe(false))
    fireEvent.click(confirm())
    await waitFor(() => expect(api.startConectaConnection).toHaveBeenCalledWith({ pairingCode: 'ABCD-2345', clientId: 'exemplo' }))
  })

  it('conectado: quem e quando, "Desconectar" com confirmação e a lista do que ele pode fazer', async () => {
    usePage({ data: partnerPage({ connection: connection({ lastUsedAt: '2026-12-01T10:00:00Z' }) as never }) })
    vi.mocked(api.disconnectPartnerApp).mockResolvedValue(undefined as never)
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('O que o Aplicativo Exemplo pode fazer')).toBeTruthy()
    expect(screen.getByText(/Conectado em/)).toBeTruthy()
    expect(screen.getByText(/Último uso em/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Desconectar' }))
    expect(await screen.findByText('Desconectar o Aplicativo Exemplo?')).toBeTruthy()
    fireEvent.click(screen.getAllByRole('button', { name: 'Desconectar' }).at(-1)!)
    await waitFor(() => expect(api.disconnectPartnerApp).toHaveBeenCalledWith('exemplo'))
  })

  it('suspensa pela validade: situação com uma ação, "Autorizar de novo"', async () => {
    usePage({ data: partnerPage({ connection: connection({ status: 'Suspended', reason: 'ReconsentDue' }) as never }) })
    vi.spyOn(browser, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.startConectaConnection).mockResolvedValue({ redirectUrl: 'https://exemplo.test/c' })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Precisa autorizar de novo')).toBeTruthy()
    expect(screen.getByText(/está parado até um Proprietário autorizar de novo/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Autorizar de novo' }))
    await waitFor(() => expect(api.startConectaConnection).toHaveBeenCalledWith({ pairingCode: null, clientId: 'exemplo' }))
  })

  it('suspenso pelo BemAqui: texto fixo, sem o motivo interno e sem "Conectar"', async () => {
    usePage({ data: partnerPage({ appStatus: 'Suspended' }) })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Suspenso pelo BemAqui')).toBeTruthy()
    expect(screen.getByText(/Fale com o suporte do BemAqui/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Conectar' })).toBeNull()
  })

  it('client_id fora do formato do servidor nem é consultado: mostra "não encontrado"', async () => {
    for (const bad of ['A_B!', 'ab', 'x'.repeat(41), '-abc', '../conecta']) {
      route.clientId = bad
      usePage({ isPending: true })
      const view = renderPage(() => <PartnerAppPage />)
      expect(await screen.findByText('Aplicativo não encontrado.')).toBeTruthy()
      expect(vi.mocked(api.useGetPartnerApp).mock.calls.at(-1)?.[1]?.query?.enabled).toBe(false)
      view.unmount()
    }

    route.clientId = 'exemplo.app-1_x'
    usePage({ data: partnerPage() })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('O que o Aplicativo Exemplo pode pedir')).toBeTruthy()
    expect(vi.mocked(api.useGetPartnerApp).mock.calls.at(-1)?.[1]?.query?.enabled).toBe(true)
  })

  it('"pode ganhar" aparece com "Autorizar de novo"', async () => {
    usePage({ data: partnerPage({ connection: connection({ canGain: [{ scope: 'quotes.create', text: 'Abrir pedidos de orçamento' }] }) as never }) })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('O Aplicativo Exemplo pode ganhar: Abrir pedidos de orçamento')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Autorizar de novo' })).toBeTruthy()
  })

  it('quem não é Proprietário vê os botões desabilitados com o motivo; aplicativo não configurado explica', async () => {
    usePage({ data: partnerPage({ configured: false }) })
    renderPage(() => <PartnerAppPage />, viewer)
    const button = (await screen.findByRole('button', { name: 'Conectar' })) as HTMLButtonElement
    expect(button.disabled).toBe(true)
    expect(screen.getByText(ONLY_OWNER_TEXT)).toBeTruthy()
    expect(screen.getByText('Este aplicativo ainda não está pronto para conectar. Fale com o suporte do BemAqui.')).toBeTruthy()
  })

  it('404 mostra "Aplicativo não encontrado." com o caminho de volta; módulo não liberado mostra a tela padrão; erro oferece tentar de novo', async () => {
    usePage({ isError: true, error: new ApiError(404, { detail: 'Aplicativo não encontrado.' }), data: undefined })
    const first = renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Aplicativo não encontrado.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver aplicativos' })).toBeTruthy()
    first.unmount()

    usePage({ isError: true, error: new ApiError(403, { detail: 'x', code: 'module_not_released' }), data: undefined })
    const second = renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Funcionalidade não liberada nessa versão do sistema.')).toBeTruthy()
    second.unmount()

    usePage({ isError: true, error: new ApiError(500, { detail: 'x' }), data: undefined })
    renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Não foi possível carregar o aplicativo.')).toBeTruthy()
  })

  it('volta do aplicativo: ativo mostra a conexão e o próximo passo; senão "Finalizando" e, passadas as tentativas, a mensagem de não concluída', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?conectado=1')
    usePage({ data: partnerPage({ connection: connection() as never }) })
    const first = renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Conectado ao Aplicativo Exemplo. Ele já pode enviar e ler o que você autorizou.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver eventos enviados' })).toBeTruthy()
    first.unmount()

    usePage({ data: partnerPage() })
    const second = renderPage(() => <PartnerAppPage />)
    expect(await screen.findByText('Finalizando a conexão…')).toBeTruthy()
    second.unmount()

    renderPage(() => <ReturnBanner page={partnerPage()} active={false} gaveUp />)
    expect(await screen.findByText('A conexão com o Aplicativo Exemplo não foi concluída.')).toBeTruthy()
  })
})

describe('Autorizar um aplicativo parceiro (INT-06b CA 11)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    route.clientId = 'exemplo'
  })

  const consent: AuthorizeInspection = {
    outcome: 'consent', errorCode: null, message: null, redirectTo: null, appName: 'Aplicativo Exemplo', accountLabel: null, tenantName: 'Empresa A',
    granted: [{ scope: 'finance.view', text: 'Ver cobranças' }], notHeld: [{ scope: 'sales.view', text: 'Ver pedidos de venda' }], settingsPath: '/app/configuracoes/integracoes/aplicativos/exemplo',
  }

  it('os textos levam o nome do aplicativo; a volta diz para onde vai', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?response_type=code&client_id=exemplo&intent=i1')
    vi.spyOn(browser, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.inspectOAuthAuthorize).mockResolvedValue(consent)
    vi.mocked(api.consentOAuthAuthorize).mockResolvedValue({ redirectTo: 'https://exemplo.test/cb' })
    renderPage(() => <OAuthAuthorizePage />)
    expect(await screen.findByText('O que o Aplicativo Exemplo poderá fazer')).toBeTruthy()
    expect(screen.getByText('O Aplicativo Exemplo não vai receber, porque você não tem esse acesso')).toBeTruthy()
    expect(screen.getByText(/Configurações → Integrações → Aplicativo Exemplo\./)).toBeTruthy()
    fireEvent.change(screen.getByLabelText('Código do aplicativo autenticador'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Autorizar' }))
    expect(await screen.findByText('Conectado. Voltando ao Aplicativo Exemplo…')).toBeTruthy()
  })

  it('o erro leva à tela do aplicativo; sem aplicativo conhecido, à lista', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?client_id=exemplo&intent=i1')
    vi.mocked(api.inspectOAuthAuthorize).mockResolvedValue({ ...consent, outcome: 'error', message: 'Este pedido de conexão não foi iniciado por você neste ERP.', granted: [], notHeld: [] })
    const first = renderPage(() => <OAuthAuthorizePage />)
    const link = await screen.findByRole('link', { name: 'Ir para Integrações → Aplicativo Exemplo' })
    expect(link.getAttribute('href')).toBe('/app/configuracoes/integracoes/aplicativos/exemplo')
    first.unmount()

    vi.mocked(api.inspectOAuthAuthorize).mockResolvedValue({ ...consent, outcome: 'error', appName: null, settingsPath: null, granted: [], notHeld: [] })
    renderPage(() => <OAuthAuthorizePage />)
    const list = await screen.findByRole('link', { name: 'Ir para Integrações → Aplicativos' })
    expect(list.getAttribute('href')).toBe('/app/configuracoes/integracoes/aplicativos')
  })

  it('Conecta (sem client_id ou client_id do Conecta): textos de antes, mesmo sem appName do servidor', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?response_type=code&intent=i1')
    let resolve: (value: AuthorizeInspection) => void = () => undefined
    vi.mocked(api.inspectOAuthAuthorize).mockReturnValue(new Promise((r) => { resolve = r }))
    const first = renderPage(() => <OAuthAuthorizePage />)
    expect(await screen.findByRole('heading', { name: 'Autorizar o Conecta' })).toBeTruthy()
    resolve({ ...consent, outcome: 'error', appName: null, settingsPath: null, message: 'O Conecta usou uma credencial antiga. Conecte de novo.', granted: [], notHeld: [] })
    const link = await screen.findByRole('link', { name: 'Ir para Integrações → Conecta' })
    expect(link.getAttribute('href')).toBe('/app/configuracoes/integracoes/conecta')
    first.unmount()

    vi.spyOn(browser, 'search').mockReturnValue('?client_id=conecta&intent=i1')
    vi.mocked(api.inspectOAuthAuthorize).mockRejectedValue(new Error('falhou'))
    renderPage(() => <OAuthAuthorizePage />)
    const failed = await screen.findByRole('link', { name: 'Ir para Integrações → Conecta' })
    expect(failed.getAttribute('href')).toBe('/app/configuracoes/integracoes/conecta')
  })

  it('sem o módulo dos parceiros (INT-11 CA 28): a tela padrão de módulo não liberado, e não o erro genérico', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?client_id=nao-existe&intent=i1')
    vi.mocked(api.inspectOAuthAuthorize).mockRejectedValue(new ApiError(403, { detail: 'x', code: 'module_not_released', module: 'partner_apps' }))
    renderPage(() => <OAuthAuthorizePage />)
    expect(await screen.findByText('Funcionalidade não liberada nessa versão do sistema.')).toBeTruthy()
    expect(screen.getByRole('heading', { name: 'Aplicativos parceiros' })).toBeTruthy()
    expect(screen.queryByText(/Não foi possível conferir o pedido/)).toBeNull()
  })

  it('parceiro: título e erro ficam neutros enquanto o servidor não confirma o aplicativo', async () => {
    vi.spyOn(browser, 'search').mockReturnValue('?client_id=exemplo&intent=i1')
    vi.mocked(api.inspectOAuthAuthorize).mockReturnValue(new Promise(() => undefined))
    renderPage(() => <OAuthAuthorizePage />)
    expect(await screen.findByRole('heading', { name: 'Autorizar aplicativo' })).toBeTruthy()
    expect(screen.queryByText(/Conecta/)).toBeNull()
  })
})
