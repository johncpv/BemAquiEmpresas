import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import * as messages from '@/components/ui/messages'
import type { ChannelAccountDetail, HealthAccessItem, HealthFailureItem, HealthNoticesItem, HealthQueueItem, HealthSummaryItem } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelAccountPage } from './ChannelAccountPage'
import { ChannelHealthPage } from './ChannelHealthPage'
import { ChannelsOverviewPage } from './ChannelsOverviewPage'
import { chipLook, failureLook, reasonText } from './health'
import { HealthSummary } from './HealthSummary'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelHealthSummary: vi.fn(),
  useGetChannelHealthQueue: vi.fn(),
  useGetChannelHealthFailures: vi.fn(),
  useGetChannelHealthAccess: vi.fn(),
  useGetChannelHealthNotices: vi.fn(),
  useListChannelAccounts: vi.fn(),
  useGetChannelAccount: vi.fn(),
  useChannelAccountOptions: vi.fn(),
  resendSyncRequest: vi.fn(),
  syncChannelAccountNow: vi.fn(),
  updateChannelAccountEmailNotices: vi.fn(),
  useGetAuditHistory: () => ({ isPending: false, isError: false, data: { items: [], total: 0, page: 1, pageSize: 20 } }),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
  notifyError: vi.fn(),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useParams: () => ({ id: 'acc-1' }),
}))

const summary = (over: Partial<HealthSummaryItem> = {}): HealthSummaryItem => ({
  accountId: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', status: 'Connected', channelReleased: true, chip: 'Ok', reason: 'ok',
  reasonCount: null, reasonAt: null, importOrdersEnabled: false, publishStockEnabled: false, publishPriceEnabled: false, ...over,
})
const queueItem = (over: Partial<HealthQueueItem> = {}): HealthQueueItem => ({ accountId: 'acc-1', channelName: 'Canal Teste', name: 'Loja Teste', pending: 3, oldestAt: '2026-12-05T12:00:00Z', delayMinutes: 4, throttledUntil: null, ...over })
const failure = (over: Partial<HealthFailureItem> = {}): HealthFailureItem => ({ accountId: 'acc-1', channelName: 'Canal Teste', name: 'Loja Teste', cause: 'channel_down', count: 2, lastAt: '2026-12-05T12:00:00Z', requestId: null, ...over })
const accessItem = (over: Partial<HealthAccessItem> = {}): HealthAccessItem => ({ accountId: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', status: 'Connected', channelReleased: true, expiresAt: null, daysLeft: null, appPaused: false, appPausedUntil: null, ...over })

const noticesItem = (over: Partial<HealthNoticesItem> = {}): HealthNoticesItem => ({ accountId: 'acc-1', channelName: 'Canal Teste', name: 'Loja Teste', received: 0, recovered: 0, ...over })

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, hidden: false, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})

const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

function setup(blocks: { summary?: unknown; queue?: unknown; failures?: unknown; access?: unknown; notices?: unknown } = {}) {
  vi.mocked(api.useGetChannelHealthSummary).mockReturnValue((blocks.summary ?? query([summary()])) as never)
  vi.mocked(api.useGetChannelHealthQueue).mockReturnValue((blocks.queue ?? query([queueItem()])) as never)
  vi.mocked(api.useGetChannelHealthFailures).mockReturnValue((blocks.failures ?? query([])) as never)
  vi.mocked(api.useGetChannelHealthAccess).mockReturnValue((blocks.access ?? query([accessItem()])) as never)
  vi.mocked(api.useGetChannelHealthNotices).mockReturnValue((blocks.notices ?? query([noticesItem()])) as never)
}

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

afterEach(() => vi.clearAllMocks())

describe('chips e textos (CA 2 e 3)', () => {
  it('cada chip tem texto e ícone; canal desligado não é "Parado"', () => {
    expect(chipLook('Ok').label).toBe('Tudo certo')
    expect(chipLook('Attention').label).toBe('Atenção')
    expect(chipLook('Stopped').label).toBe('Parado')
    expect(chipLook('NotReleased').label).toBe('Canal não liberado')
    expect(chipLook('NotReleased').label).not.toBe(chipLook('Stopped').label)
  })

  it('as frases dos motivos são fixas e usam o vocabulário da revisão', () => {
    const base = { channelName: 'Mercado Livre' }
    expect(reasonText({ ...base, reason: 'access_expiring', reasonCount: 3 })).toBe('O acesso à conta vence em 3 dias.')
    expect(reasonText({ ...base, reason: 'access_expiring', reasonCount: 1 })).toBe('O acesso à conta vence em 1 dia.')
    expect(reasonText({ ...base, reason: 'app_paused' })).toBe('O Mercado Livre está temporariamente indisponível no BemAqui. Não é um problema da sua conta.')
    expect(reasonText({ ...base, reason: 'access_expired' })).toContain('Acesso vencido')
    expect(reasonText({ ...base, reason: 'calls_failed', reasonCount: 12 })).toBe('12 chamadas falharam. Veja as falhas abaixo.')
    for (const code of ['ok', 'not_released', 'access_expired', 'account_paused', 'queue_stopped', 'app_paused', 'throttled', 'calls_failed', 'access_expiring', 'queue_delayed', 'x']) {
      expect(reasonText({ ...base, reason: code, reasonCount: 2, reasonAt: '2026-12-05T17:20:00Z' })).not.toMatch(/token|rate limit|429|dead letter/i)
    }
  })

  it('cada causa de falha tem texto fixo e a ação das telas', () => {
    expect(failureLook('access_expired')).toEqual({ text: 'O canal não aceita mais o acesso desta conta.', action: 'reauthorize' })
    expect(failureLook('channel_down').action).toBe('retry-now')
    expect(failureLook('request_stopped').action).toBe('resend')
    expect(failureLook('app_paused').action).toBe('none')
    expect(failureLook('throttled').text).toBe('O canal pediu para esperar. Nada se perde; a fila continua sozinha.')
    expect(failureLook('desconhecida').action).toBe('none')
  })
})

describe('tela da saúde (CA 2, 3, 5, 13)', () => {
  it('mostra o chip e a frase de cada conta antes dos detalhes e os três blocos', async () => {
    setup({
      summary: query([summary(), summary({ accountId: 'acc-2', name: 'Outra', chip: 'Attention', reason: 'access_expiring', reasonCount: 3 }), summary({ accountId: 'acc-3', name: 'Desligada', chip: 'NotReleased', reason: 'not_released', channelReleased: false })]),
      access: query([accessItem({ daysLeft: 3 }), accessItem({ accountId: 'acc-2', status: 'AccessExpired' }), accessItem({ accountId: 'acc-4', appPaused: true })]),
    })
    await renderPage(() => <ChannelHealthPage />)
    const top = screen.getByLabelText('Resumo por conta')
    expect(within(top).getByText('Tudo certo')).not.toBeNull()
    expect(within(top).getByText('Atenção')).not.toBeNull()
    expect(within(top).getByText('Canal não liberado')).not.toBeNull()
    expect(within(top).queryByText('Parado')).toBeNull()
    expect(within(top).getByText('O acesso à conta vence em 3 dias.')).not.toBeNull()
    for (const name of ['Fila', 'Falhas', 'Acesso à conta']) expect(screen.getByLabelText(name)).not.toBeNull()
    const access = screen.getByLabelText('Acesso à conta')
    expect(within(access).getByText('O acesso à conta vence em 3 dias.')).not.toBeNull()
    expect(within(access).getByText('Acesso vencido.')).not.toBeNull()
    expect(within(access).getByText('O Canal Teste está temporariamente indisponível no BemAqui. Não é um problema da sua conta.')).not.toBeNull()
    expect(within(access).getByRole('link', { name: 'Reautorizar' })).not.toBeNull()
  })

  it('a fila mostra quantas esperam, a mais antiga e a hora em que o canal volta ao ritmo', async () => {
    setup({ queue: query([queueItem({ pending: 142, throttledUntil: '2026-12-05T17:20:00Z' })]) })
    await renderPage(() => <ChannelHealthPage />)
    const block = screen.getByLabelText('Fila')
    expect(block.textContent).toContain('142 chamadas esperam')
    expect(block.textContent).toContain('a mais antiga desde')
    expect(block.textContent).toContain('O canal limitou as chamadas; voltaremos ao ritmo normal às 14:20.')
  })

  it('estados: carregando, vazio e erro; erro de um bloco não derruba os outros', async () => {
    const refetch = vi.fn()
    setup({ summary: query(undefined, { isPending: true }), queue: query(undefined, { isError: true, refetch }), failures: query([]) })
    await renderPage(() => <ChannelHealthPage />)
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull()
    expect(screen.getByText('Não foi possível ler a fila')).not.toBeNull()
    expect(screen.getByText('Nenhuma falha.')).not.toBeNull()
    expect(screen.getByLabelText('Acesso à conta').textContent).toContain('Acesso em dia.')
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('sem conta, o vazio diz o que fazer; com erro no resumo, a mensagem pede nova tentativa', async () => {
    setup({ summary: query([]) })
    const first = await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByText('Conecte uma conta para acompanhar a saúde.')).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Conectar conta' })).not.toBeNull()
    first.unmount()
    const refetch = vi.fn()
    setup({ summary: query(undefined, { isError: true, refetch }) })
    await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByText('Não foi possível ler a saúde da integração')).not.toBeNull()
    fireEvent.click(screen.getAllByRole('button', { name: 'Tentar de novo' })[0])
    expect(refetch).toHaveBeenCalled()
  })
})

describe('falhas e o próximo passo (CA 6)', () => {
  it('com editar: "Reenviar" chama a rota do pedido e confirma com o mesmo verbo', async () => {
    vi.mocked(api.resendSyncRequest).mockResolvedValue({} as never)
    setup({ failures: query([failure({ cause: 'request_stopped', requestId: 'req-1', count: 1 })]) })
    await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByText('Uma chamada ao canal parou depois de várias tentativas.')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Reenviar' }))
    await waitFor(() => expect(api.resendSyncRequest).toHaveBeenCalledWith('req-1'))
    await waitFor(() => expect(messages.notifySuccess).toHaveBeenCalledWith('Reenviado'))
  })

  it('com editar: "Tentar agora" age na conta', async () => {
    vi.mocked(api.syncChannelAccountNow).mockResolvedValue(0 as never)
    setup({ failures: query([failure()]) })
    await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByText('O canal não respondeu. Tentamos de novo a cada poucos minutos.')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar agora' }))
    await waitFor(() => expect(api.syncChannelAccountNow).toHaveBeenCalledWith('acc-1'))
  })

  it('sem editar: a linha mostra o motivo e não o botão', async () => {
    setup({ failures: query([failure(), failure({ cause: 'request_stopped', requestId: 'req-1' })]) })
    await renderPage(() => <ChannelHealthPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Tentar agora' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Reenviar' })).toBeNull()
    expect(screen.getAllByText('Peça a quem edita os canais de venda para fazer isto.').length).toBe(2)
  })

  it('causa só informativa não oferece botão; nenhum texto bruto do canal aparece', async () => {
    setup({ failures: query([failure({ cause: 'app_paused', count: 1 }), failure({ cause: 'throttled', count: 1 })]) })
    await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByText(/É do nosso lado: suas contas continuam conectadas/)).not.toBeNull()
    expect(within(screen.getByRole('region', { name: 'Falhas' })).queryByRole('button')).toBeNull()
    expect(document.body.textContent).not.toMatch(/token|rate limit|429|dead letter/i)
  })
})

describe('números do dia e avisos recuperados (MKT-01b CA 13)', () => {
  it('mostra os avisos recebidos e os recuperados de cada conta, em uma coluna no celular', async () => {
    setup({ notices: query([noticesItem({ received: 14, recovered: 3 })]) })
    await renderPage(() => <ChannelHealthPage />)
    const block = screen.getByLabelText('Números do dia')
    expect(within(block).getByText('Avisos recebidos')).not.toBeNull()
    expect(within(block).getByText('14')).not.toBeNull()
    expect(within(block).getByText('Recuperados pela conferência')).not.toBeNull()
    expect(within(block).getByText('3')).not.toBeNull()
    const grid = block.querySelector('dl')!
    expect(grid.className).toContain('grid-cols-1')
    expect(grid.className).toContain('sm:grid-cols-2')
    expect(block.textContent).not.toMatch(/webhook|tópico|payload/i)
  })

  it('estados: carregando, vazio e erro com nova tentativa', async () => {
    setup({ notices: query(undefined, { isPending: true }), summary: query([summary()]) })
    const loading = await renderPage(() => <ChannelHealthPage />)
    expect(screen.getByLabelText('Números do dia').querySelector('[aria-busy="true"]')).not.toBeNull()
    loading.unmount()
    setup({ notices: query([noticesItem()]) })
    const empty = await renderPage(() => <ChannelHealthPage />)
    expect(within(screen.getByLabelText('Números do dia')).getByText('Nenhum aviso recebido ainda.')).not.toBeNull()
    empty.unmount()
    const refetch = vi.fn()
    setup({ notices: query(undefined, { isError: true, refetch }) })
    await renderPage(() => <ChannelHealthPage />)
    const block = screen.getByLabelText('Números do dia')
    expect(within(block).getByText('Não foi possível ler os números do dia')).not.toBeNull()
    fireEvent.click(within(block).getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('o aviso de avisos recuperados oferece "Ver o que foi recuperado" (aba Avisos da conta), mesmo sem editar', async () => {
    setup({ failures: query([failure({ cause: 'webhook_gap', count: 1 })]) })
    await renderPage(() => <ChannelHealthPage />, navigationOf(['view']))
    const failures = screen.getByRole('region', { name: 'Falhas' })
    expect(within(failures).getByText(/recuperou avisos que não tinham chegado/)).not.toBeNull()
    const link = within(failures).getByRole('link', { name: 'Ver o que foi recuperado' })
    expect(link.getAttribute('href')).toBe('/app/canais/contas/acc-1?aba=avisos')
    expect(within(failures).queryByText('Peça a quem edita os canais de venda para fazer isto.')).toBeNull()
  })
})

describe('Visão geral e selo da contadora (CA 7, 12)', () => {
  it('a Visão geral tem o lugar fixo da saúde, com o link, e o lugar de pendências e ocorrências', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([{ id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', status: 'Connected', statusReason: null, channelReleased: true, connectedAt: '2026-12-01T12:00:00Z' }]))
    vi.mocked(api.useGetChannelHealthSummary).mockReturnValue(query([summary({ chip: 'Attention', reason: 'throttled', reasonAt: '2026-12-05T17:20:00Z' })]))
    await renderPage(() => <ChannelsOverviewPage />)
    const card = screen.getByLabelText('Saúde da integração')
    expect(within(card).getByText('Atenção')).not.toBeNull()
    expect(within(card).getByText('O canal limitou as chamadas; voltaremos ao ritmo normal às 14:20.')).not.toBeNull()
    expect(within(card).getByRole('link', { name: 'Ver a saúde da integração' }).getAttribute('href')).toBe('/app/canais/saude')
    expect(screen.getByLabelText('Pendências e ocorrências')).not.toBeNull()
  })

  it('nenhuma tela desta história mostra o selo da contadora', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    setup({ failures: query([failure(), failure({ cause: 'access_expired', count: 1 })]) })
    const health = await renderPage(() => <ChannelHealthPage />)
    expect(health.container.textContent).not.toMatch(/contadora/i)
    health.unmount()
    const card = await renderPage(() => <HealthSummary link />)
    expect(card.container.textContent).not.toMatch(/contadora/i)
    card.unmount()
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([{ id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', status: 'Connected', statusReason: null, channelReleased: true, connectedAt: '2026-12-01T12:00:00Z' }]))
    const overview = await renderPage(() => <ChannelsOverviewPage />)
    expect(overview.container.textContent).not.toMatch(/contadora/i)
  })
})

describe('avisos por e-mail (CA 11)', () => {
  const detail = (over: Partial<ChannelAccountDetail> = {}): ChannelAccountDetail => ({
    id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', nickname: 'Loja Teste', label: null, status: 'Connected', statusReason: null,
    channelReleased: true, connectedAt: '2026-12-01T12:00:00Z', pausedAt: null, importOrdersEnabled: false, publishStockEnabled: false, publishPriceEnabled: false,
    storeId: null, storeName: null, stockLocationId: null, stockLocationName: null, emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7, ...over,
  })

  it('os dois tipos vêm ligados; desligar um e salvar chama a rota com a versão e confirma', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail()))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query({ stores: [], stockLocations: [], suggestedStockLocationId: null }))
    vi.mocked(api.updateChannelAccountEmailNotices).mockResolvedValue(detail({ emailSoldWithoutStock: false, version: 8 }) as never)
    await renderPage(() => <ChannelAccountPage />)
    const form = screen.getByRole('form', { name: 'Avisos por e-mail' })
    const sold = within(form).getByRole('checkbox', { name: /Vendido sem saldo/ }) as HTMLInputElement
    const deadline = within(form).getByRole('checkbox', { name: /Prazo de despacho vencendo/ }) as HTMLInputElement
    expect([sold.checked, deadline.checked]).toEqual([true, true])
    expect((within(form).getByRole('button', { name: 'Salvar avisos' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(sold)
    fireEvent.click(within(form).getByRole('button', { name: 'Salvar avisos' }))
    await waitFor(() => expect(api.updateChannelAccountEmailNotices).toHaveBeenCalledWith('acc-1', { soldWithoutStock: false, shippingDeadline: true, version: 7 }))
    expect(form.textContent).not.toMatch(/contadora/i)
  })

  it('sem editar, as chaves ficam só em leitura e não há botão', async () => {
    vi.mocked(api.useGetChannelAccount).mockReturnValue(query(detail()))
    vi.mocked(api.useChannelAccountOptions).mockReturnValue(query(undefined, { isPending: true }))
    await renderPage(() => <ChannelAccountPage />, navigationOf(['view']))
    const form = screen.getByRole('form', { name: 'Avisos por e-mail' })
    expect((within(form).getByRole('checkbox', { name: /Vendido sem saldo/ }) as HTMLInputElement).disabled).toBe(true)
    expect(within(form).queryByRole('button', { name: 'Salvar avisos' })).toBeNull()
  })
})
