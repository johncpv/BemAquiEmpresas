import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountDetail, ChannelAccountSummary } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelAccountPage } from './ChannelAccountPage'
import { ChannelAccountsPage } from './ChannelAccountsPage'
import { ChannelsOverviewPage } from './ChannelsOverviewPage'
import { accountLook, accountTitle, channelUnavailable, DISCONNECT_EFFECT, NOT_RELEASED_REASON, OTHER_ENVIRONMENT } from './channels'
import { navigation } from './connect'
import { IntegrationChannelsPage } from './IntegrationChannelsPage'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useGetChannelAccount: vi.fn(),
  useChannelAccountOptions: vi.fn(),
  useGetChannelAccountPrice: vi.fn(() => ({ isPending: false, isError: false, data: { priceListId: null, priceListName: null, priceListMissing: false, options: [], publishPriceEnabled: false, priceDropLimitPercent: 20, priceDropLimitCeiling: 90, publishBatchLimit: 200, canApprove: false, version: 1 }, refetch: vi.fn() })),
  updateChannelAccountParameters: vi.fn(),
  pauseChannelAccount: vi.fn(),
  resumeChannelAccount: vi.fn(),
  reauthorizeChannelAccount: vi.fn(),
  disconnectChannelAccount: vi.fn(),
  useGetAuditHistory: () => ({ isPending: false, isError: false, data: { items: [], total: 0, page: 1, pageSize: 20 } }),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
  useGetChannelHealthSummary: () => ({ isPending: false, isError: false, data: [], refetch: () => undefined }),
  updateChannelAccountEmailNotices: vi.fn(),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useParams: () => ({ id: 'acc-1' }),
}))

const summary = (over: Partial<ChannelAccountSummary> = {}): ChannelAccountSummary => ({
  id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', status: 'Connected', statusReason: null, channelReleased: true,
  connectedAt: '2026-12-01T12:00:00Z', ...over,
})
const detail = (over: Partial<ChannelAccountDetail> = {}): ChannelAccountDetail => ({
  ...summary(), nickname: 'Loja Teste', label: null, pausedAt: null, importOrdersEnabled: false, publishStockEnabled: false, publishPriceEnabled: false,
  storeId: null, storeName: null, stockLocationId: null, stockLocationName: null, emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7, ...over,
})

const modules = (actions: string[], released = true): PermissionModule[] => [
  { code: 'settings', name: 'Configurações', area: 'Sistema', released: true, enabled: true, actions: ['view', 'edit'] },
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released, enabled: released && actions.length > 0, actions, hidden: !released, description: 'Canais de venda conecta a sua conta de marketplace, traz os pedidos para o sistema e mantém estoque e preço.' },
]
const navigationOf = (actions: string[], released = true): NavigationValue => ({
  ...buildNavigation(modules(actions, released), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})

async function renderPage(ui: () => ReactNode, nav: NavigationValue = navigationOf(['view', 'edit'])) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider>
        <NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider>
      </ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

afterEach(() => vi.clearAllMocks())

describe('menu de Canais de venda (MKT-00a CA 7)', () => {
  it('liberado por exceção: aparece na área Loja com as abas Visão geral, Contas, Anúncios, Pedidos, Pendências, Resultado e Saúde', async () => {
    const nav = buildNavigation(modules(['view', 'edit']), true)
    const store = nav.areas.find((a) => a.key === 'Loja')
    expect(store?.modules.map((m) => m.code)).toContain('marketplaces')
    expect(nav.all.find((m) => m.code === 'marketplaces')?.tabs.map((t) => t.label)).toEqual(['Visão geral', 'Contas', 'Anúncios', 'Pedidos', 'Pendências', 'Ocorrências', 'Resultado', 'Repasses', 'Saúde'])
  })

  it('fora de todos os perfis e sem liberação: oculto no menu e na busca, mas a rota conhece o módulo com cadeado', async () => {
    const nav = buildNavigation(modules(['view', 'edit'], false), true)
    expect(nav.areas.flatMap((a) => a.modules).map((m) => m.code)).not.toContain('marketplaces')
    expect(nav.all.find((m) => m.code === 'marketplaces')?.locked).toBe(true)
  })
})

describe('regras de exibição (CA 17 e 19)', () => {
  it('"Canal não liberado" vale por cima da situação gravada; "Pausada" é só de pessoa', async () => {
    expect(accountLook({ status: 'Paused', channelReleased: false }).label).toBe('Canal não liberado')
    expect(accountLook({ status: 'Connected', channelReleased: true }).label).toBe('Conectada')
    expect(accountLook({ status: 'AccessExpired', channelReleased: true }).label).toBe('Acesso vencido')
    expect(accountLook({ status: 'Paused', channelReleased: true }).label).toBe('Pausada')
    expect(accountLook({ status: 'Disconnected', channelReleased: true }).label).toBe('Desconectada')
    expect(accountTitle({ channelName: 'Canal Teste', name: 'Loja Teste' })).toBe('Canal Teste — Loja Teste')
  })
})

describe('lista de contas (CA 19)', () => {
  it('mostra conta, situação com texto e data; canal não liberado com o motivo', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([summary(), summary({ id: 'acc-2', name: 'Outra', channelReleased: false, status: 'Paused' })]))
    await renderPage(() => <ChannelAccountsPage />)
    expect(screen.getAllByText('Canal Teste — Loja Teste').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Conectada').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Canal não liberado').length).toBeGreaterThan(0)
    expect(screen.getAllByText(NOT_RELEASED_REASON).length).toBeGreaterThan(0)
    expect(screen.getAllByText('01/12/2026').length).toBeGreaterThan(0)
    expect(screen.queryByText(/token/i)).toBeNull()
  })

  it('carregando, vazio e erro têm tela própria', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query(undefined, { isPending: true }))
    const first = await renderPage(() => <ChannelAccountsPage />)
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull()
    first.unmount()

    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    const second = await renderPage(() => <ChannelAccountsPage />)
    expect(screen.getByText('Nenhuma conta conectada.')).not.toBeNull()
    expect(screen.getByText(/Conecte a conta que você já tem no marketplace para receber os pedidos e manter o estoque certo\./)).not.toBeNull()
    second.unmount()

    const refetch = vi.fn()
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query(undefined, { isError: true, refetch }))
    await renderPage(() => <ChannelAccountsPage />)
    expect(screen.getByText('Não foi possível carregar as contas. Tente de novo; se continuar, veja a Saúde da integração.')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })
})

describe('visão geral (CA 20)', () => {
  it('sem conta, o vazio explica o módulo e aponta o próximo passo', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    await renderPage(() => <ChannelsOverviewPage />)
    expect(screen.getByText('Nenhuma conta conectada.')).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Ver as contas' })).not.toBeNull()
  })

  it('com contas, mostra quantas estão conectadas', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([summary(), summary({ id: 'acc-2', status: 'AccessExpired' })]))
    await renderPage(() => <ChannelsOverviewPage />)
    expect(screen.getByText('Acesso vencido')).not.toBeNull()
    expect(screen.getByLabelText('Situação das contas').textContent).toContain('1 de 2 conectadas.')
  })
})

describe('Configurações → Integrações (CA 20)', () => {
  it('um só cartão "Canais de venda" com os chips das contas e o link, sem credenciais do aplicativo', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([summary()]))
    await renderPage(() => <IntegrationChannelsPage />)
    const card = screen.getByRole('region', { name: 'Canais de venda' })
    expect(within(card).getByText('Conectada')).not.toBeNull()
    expect(within(card).getByRole('link', { name: 'Abrir Canais de venda' })).not.toBeNull()
    expect(screen.queryByText(/segredo|credencial|token/i)).toBeNull()
  })

  it('o atalho aparece na navegação de Integrações só com o módulo liberado', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    const on = await renderPage(() => <IntegrationChannelsPage />)
    expect(screen.getByRole('link', { name: 'Canais de venda' })).not.toBeNull()
    on.unmount()
    await renderPage(() => <IntegrationChannelsPage />, navigationOf(['view', 'edit'], false))
    expect(screen.queryByRole('navigation', { name: 'Integrações' })?.textContent ?? '').not.toContain('Canais de venda')
  })
})

describe('detalhe da conta (CA 15, 16 e 19)', () => {
  const options = { stores: [{ id: 'st-1', name: 'Loja do Centro' }], stockLocations: [{ id: 'loc-1', name: 'Local principal' }], suggestedStockLocationId: 'loc-1' }

  it('com edição: o local principal já vem sugerido, salva com a versão lida e a chave de envio fica desligada', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail()))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(options))
    vi.mocked(api.updateChannelAccountParameters).mockResolvedValue(detail({ label: 'Minha loja', version: 8 }))
    await renderPage(() => <ChannelAccountPage />)
    expect(screen.getByRole('heading', { name: 'Canal Teste — Loja Teste' })).not.toBeNull()
    expect((screen.getByLabelText('Local de estoque') as HTMLSelectElement).value).toBe('loc-1')
    expect(screen.getAllByText('Desligado')).toHaveLength(3)
    fireEvent.change(screen.getByLabelText('Apelido no sistema'), { target: { value: 'Minha loja' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar parâmetros' }))
    await waitFor(() => expect(api.updateChannelAccountParameters).toHaveBeenCalledWith('acc-1', { label: 'Minha loja', storeId: null, stockLocationId: 'loc-1', version: 7 }))
  })

  it('422 por campo aparece no campo; 409 pede para recarregar', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail({ stockLocationId: 'loc-1' })))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(options))
    vi.mocked(api.updateChannelAccountParameters).mockRejectedValueOnce(new ApiError(422, { errors: { storeId: ['Escolha uma loja ativa.'] } }))
    await renderPage(() => <ChannelAccountPage />)
    fireEvent.change(screen.getByLabelText('Apelido no sistema'), { target: { value: 'X' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar parâmetros' }))
    expect(await screen.findByText('Escolha uma loja ativa.')).not.toBeNull()
    vi.mocked(api.updateChannelAccountParameters).mockRejectedValueOnce(new ApiError(409, { code: 'concurrency_conflict' }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar parâmetros' }))
    expect(await screen.findByText(/Outra pessoa alterou esta conta/)).not.toBeNull()
  })

  it('"Pausar" confirma com o mesmo verbo, diz o efeito e manda a versão', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail()))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(options))
    vi.mocked(api.pauseChannelAccount).mockResolvedValue(detail({ status: 'Paused', version: 8 }))
    await renderPage(() => <ChannelAccountPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Pausar' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText(/o sistema não traz pedidos nem mexe no estoque e no preço do canal/)).not.toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Pausar' }))
    await waitFor(() => expect(api.pauseChannelAccount).toHaveBeenCalledWith('acc-1', { version: 7 }))
  })

  it('"Retomar" diz que o que aconteceu no canal será importado', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail({ status: 'Paused', pausedAt: '2026-12-02T10:00:00Z' })))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(options))
    await renderPage(() => <ChannelAccountPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Retomar' }))
    expect(await screen.findByText(/será importado ao retomar/)).not.toBeNull()
  })

  it('sem marketplaces.edit: campos em leitura e sem Pausar nem Salvar', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail({ storeName: 'Loja do Centro', stockLocationName: 'Local principal', storeId: 'st-1', stockLocationId: 'loc-1' })))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(undefined, { isPending: true }))
    await renderPage(() => <ChannelAccountPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Pausar' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Salvar parâmetros' })).toBeNull()
    expect((screen.getByLabelText('Apelido no sistema') as HTMLInputElement).disabled).toBe(true)
  })

  it('canal não liberado: somente leitura, com o motivo, sem Pausar', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail({ channelReleased: false, status: 'Connected' })))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(undefined, { isPending: true }))
    await renderPage(() => <ChannelAccountPage />)
    expect(screen.getByText('Canal não liberado')).not.toBeNull()
    expect(screen.getByText(NOT_RELEASED_REASON)).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Pausar' })).toBeNull()
  })

  it('carregando, 404 e erro', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(undefined, { isPending: true }))
    const a = await renderPage(() => <ChannelAccountPage />)
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull()
    a.unmount()
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(undefined, { isError: true, error: new ApiError(404, {}) }))
    const b = await renderPage(() => <ChannelAccountPage />)
    expect(screen.getByText('Conta não encontrada.')).not.toBeNull()
    b.unmount()
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(undefined, { isError: true, error: new ApiError(500, {}) }))
    await renderPage(() => <ChannelAccountPage />)
    expect(screen.getByText('Não foi possível carregar a conta.')).not.toBeNull()
  })
})

describe('acesso à conta (MKT-00b2 CA 9, 15 a 18)', () => {
  const all = ['view', 'create', 'edit', 'delete']
  const ready = (over: Partial<ChannelAccountDetail> = {}) => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail(over)))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(undefined, { isPending: true }))
  }

  it('"Acesso vencido": "Reautorizar" em destaque leva à URL do canal', async () => {
    ready({ status: 'AccessExpired' })
    const assign = vi.spyOn(navigation, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.reauthorizeChannelAccount).mockResolvedValue({ authorizationUrl: 'https://auth.canal.example/authorize?state=x' } as never)
    await renderPage(() => <ChannelAccountPage />, navigationOf(all))
    fireEvent.click(screen.getByRole('button', { name: 'Reautorizar' }))
    await waitFor(() => expect(assign).toHaveBeenCalledWith('https://auth.canal.example/authorize?state=x'))
    expect(api.reauthorizeChannelAccount).toHaveBeenCalledWith('acc-1')
  })

  it('validade perto do fim mostra o aviso em dias, sem a palavra token', async () => {
    ready({ accessEndsInDays: 3 })
    const { container } = await renderPage(() => <ChannelAccountPage />, navigationOf(all))
    expect(screen.getByText('O acesso à conta vence em 3 dias.')).not.toBeNull()
    expect(container.textContent?.toLowerCase()).not.toContain('token')
  })

  it('canal indisponível: a mensagem diz que não é problema da conta e não oferece reautorizar', async () => {
    ready({ channelUnavailable: true })
    await renderPage(() => <ChannelAccountPage />, navigationOf(all))
    expect(screen.getByText(channelUnavailable('Canal Teste'))).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Reautorizar' })).toBeNull()
  })

  it('conta de outro ambiente: aviso, "Reautorizar" e sem "Retomar"', async () => {
    ready({ status: 'Paused', pausedByEnvironment: true })
    await renderPage(() => <ChannelAccountPage />, navigationOf(all))
    expect(screen.getByText(OTHER_ENVIRONMENT)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Reautorizar' })).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Retomar' })).toBeNull()
  })

  it('"Desconectar" diz o efeito, só confirma com o nome digitado e manda o nome', async () => {
    ready()
    vi.mocked(api.disconnectChannelAccount).mockResolvedValue(undefined as never)
    await renderPage(() => <ChannelAccountPage />, navigationOf(all))
    fireEvent.click(screen.getByRole('button', { name: 'Desconectar' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText(DISCONNECT_EFFECT)).not.toBeNull()
    const confirm = within(dialog).getByRole('button', { name: 'Desconectar' }) as HTMLButtonElement
    expect(confirm.disabled).toBe(true)
    fireEvent.change(within(dialog).getByLabelText(/digite o nome da conta/), { target: { value: 'Loja Teste' } })
    fireEvent.click(confirm)
    await waitFor(() => expect(api.disconnectChannelAccount).toHaveBeenCalledWith('acc-1', { name: 'Loja Teste' }))
  })

  it('sem marketplaces.create nem marketplaces.delete: nem Reautorizar nem Desconectar', async () => {
    ready({ status: 'AccessExpired' })
    await renderPage(() => <ChannelAccountPage />, navigationOf(['view', 'edit']))
    expect(screen.queryByRole('button', { name: 'Reautorizar' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Desconectar' })).toBeNull()
  })
})
