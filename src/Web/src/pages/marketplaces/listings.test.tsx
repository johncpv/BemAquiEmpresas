import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ListingDto, ListingsPageDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelListingsPage } from './ChannelListingsPage'
import { listingLook, safeChannelUrl } from './listings'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useListChannelListings: vi.fn(),
  importChannelListings: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useSearch: () => ({}),
  useNavigate: () => vi.fn(),
}))

const account = (over: Partial<ChannelAccountSummary> = {}): ChannelAccountSummary => ({
  id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', status: 'Connected', statusReason: null, channelReleased: true,
  connectedAt: '2026-12-01T12:00:00Z', ...over,
})
const listing = (over: Partial<ListingDto> = {}): ListingDto => ({
  id: 'l-1', externalId: 'L1', title: 'Mesa de jantar', sellerSku: 'SKU-1', barcode: null, status: 'Active', fulfillment: 'Seller', isCatalog: false, hasVariations: false,
  channelPrice: 1234.5, channelQuantity: 3, url: 'https://produto.canal.example.com/L1', isNew: false, removed: false, removedAt: null, variations: [], link: null, soldUnits30d: null, soldAmount30d: null, ...over,
})
const page = (items: ListingDto[], header: Partial<ListingsPageDto['header']> = {}): ListingsPageDto => ({
  items, page: 1, pageSize: 20, total: items.length,
  header: {
    accountId: 'acc-1', channelName: 'Canal Teste', accountName: 'Loja Teste', accountStatus: 'Connected', channelReleased: true, lastImportAt: '2026-12-05T11:12:00Z', importing: false,
    importedSoFar: 0, newCount: 0, activeTotal: items.length, createListingUrl: 'https://canal.example.com/anunciar', importBlockedReason: null,
    linkCounts: { unlinked: items.length, suggested: 0, linked: 0, withIssue: 0 }, unlinkedWeight: null, linkReadOnlyReason: null, ...header,
  },
})

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

async function renderPage(ui: () => ReactNode = () => <ChannelListingsPage />, nav = navigationOf(['view', 'edit'])) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

function mockData(accounts: ChannelAccountSummary[], data: ListingsPageDto | undefined, over: Record<string, unknown> = {}) {
  vi.mocked(api.useListChannelAccounts).mockReturnValue(query(accounts))
  vi.mocked(api.useListChannelListings).mockReturnValue(query(data, over))
}

afterEach(() => vi.clearAllMocks())

describe('regras de tela (MKT-00e1 CA 7)', () => {
  it('o link do canal só vale se for https, sem usuário e senha', () => {
    expect(safeChannelUrl('https://produto.canal.example.com/L1')).toBe('https://produto.canal.example.com/L1')
    for (const bad of ['http://canal.example.com/L1', 'javascript:alert(1)', 'data:text/html,<b>x</b>', '//canal.example.com', 'canal.example.com', 'https://u:p@canal.example.com/', '', null, undefined]) {
      expect(safeChannelUrl(bad as string)).toBeNull()
    }
  })

  it('a situação do anúncio sempre tem texto e ícone', () => {
    expect(listingLook('Active').label).toBe('Ativo')
    expect(listingLook('UnderReview').label).toBe('Em revisão')
    expect(listingLook('Qualquer')).toMatchObject({ tone: 'neutral' })
  })
})

describe('Anúncios (MKT-00e1 CA 15 e 16)', () => {
  it('lista título, SKU, situação, quantidade, preço e "Ver no canal" sem foto', async () => {
    mockData([account()], page([listing()]))
    const { container } = await renderPage()
    expect(screen.getAllByText('Mesa de jantar').length).toBeGreaterThan(0)
    expect(screen.getAllByText('SKU-1').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Ativo').length).toBeGreaterThan(0)
    expect(container.textContent).toContain('R$')
    expect(container.textContent).toContain('1.234,50')
    const link = screen.getAllByRole('link', { name: /Ver no Canal Teste/ })[0]
    expect(link.getAttribute('target')).toBe('_blank')
    expect(link.getAttribute('rel')).toBe('noopener noreferrer')
    expect(container.querySelector('img')).toBeNull()
    expect(screen.getByText(/Última importação:/)).toBeTruthy()
  })

  it('endereço que não é https ou veio de fora do formato não vira link', async () => {
    mockData([account()], page([listing({ url: 'javascript:alert(1)' }), listing({ id: 'l-2', externalId: 'L2', url: 'http://produto.canal.example.com/L2' }), listing({ id: 'l-3', externalId: 'L3', url: null })]))
    await renderPage()
    expect(screen.queryAllByRole('link', { name: /Ver no/ })).toHaveLength(0)
  })

  it('o título com marcação aparece como texto e nunca como HTML', async () => {
    mockData([account()], page([listing({ title: '<script>alert(1)</script><b>Mesa</b>' })]))
    const { container } = await renderPage()
    expect(screen.getAllByText('<script>alert(1)</script><b>Mesa</b>').length).toBeGreaterThan(0)
    expect(container.querySelector('script')).toBeNull()
    expect(container.querySelector('b')).toBeNull()
  })

  it('anúncio com variações é uma linha-mãe recolhível, com uma linha por variação', async () => {
    const variations = [
      { id: 'v-1', externalId: 'V1', sellerSku: 'VSKU-1', barcode: null, attributes: [{ name: 'Cor', value: 'Azul' }], channelPrice: 10, channelQuantity: 2, removed: false, link: null },
      { id: 'v-2', externalId: 'V2', sellerSku: 'VSKU-2', barcode: null, attributes: [{ name: 'Cor', value: 'Verde' }], channelPrice: 12, channelQuantity: 5, removed: false, link: null },
    ]
    mockData([account()], page([listing({ hasVariations: true, variations })]))
    await renderPage()
    expect(screen.queryByText('Variação: Cor: Azul')).toBeNull()
    const toggle = screen.getAllByRole('button', { name: /variações de Mesa de jantar/ })[0]
    expect(toggle.getAttribute('aria-expanded')).toBe('false')
    fireEvent.click(toggle)
    expect(toggle.getAttribute('aria-expanded')).toBe('true')
    expect(screen.getByText('Variação: Cor: Azul')).toBeTruthy()
    expect(screen.getByText('Variação: Cor: Verde')).toBeTruthy()
  })

  it('anúncio novo leva o chip "Novo"', async () => {
    mockData([account()], page([listing({ isNew: true })], { newCount: 1 }))
    await renderPage()
    expect(screen.getAllByText('Novo').length).toBeGreaterThan(0)
  })

  it('carregando mostra linhas-esqueleto', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    vi.mocked(api.useListChannelListings).mockReturnValue(query(undefined, { isPending: true }))
    const { container } = await renderPage()
    expect(container.querySelector('[aria-busy="true"]')).not.toBeNull()
  })

  it('sem conta: vazio com "Conectar conta"', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    vi.mocked(api.useListChannelListings).mockReturnValue(query(undefined, { isPending: true }))
    await renderPage()
    expect(screen.getByText('Conecte uma conta para ver os anúncios.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Conectar conta' })).toBeTruthy()
  })

  it('com conta e sem anúncio: vazio com "Importar anúncios de novo" e o link para criar no canal', async () => {
    mockData([account()], page([]))
    await renderPage()
    expect(screen.getByText('Nenhum anúncio encontrado nesta conta.')).toBeTruthy()
    expect(screen.getByText('Confira se a conta tem anúncios ativos no canal.')).toBeTruthy()
    const buttons = screen.getAllByRole('button', { name: 'Importar anúncios de novo' })
    expect(buttons.length).toBeGreaterThan(0)
    expect(screen.getAllByRole('link', { name: /Criar anúncio no Canal Teste \(abre em outra aba\)/ }).length).toBeGreaterThan(0)
  })

  it('erro: diz o que houve e oferece "Tentar de novo"', async () => {
    const refetch = vi.fn()
    mockData([account()], undefined, { isError: true, refetch })
    await renderPage()
    expect(screen.getByText('Não foi possível carregar os vínculos')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('importação em andamento mostra o andamento', async () => {
    mockData([account()], page([listing()], { importing: true, importedSoFar: 120 }))
    await renderPage()
    const status = screen.getByRole('status')
    expect(status.textContent).toContain('Importando os anúncios…')
    expect(status.textContent).toContain('120')
    expect(screen.getByRole('button', { name: 'Importar anúncios de novo' }).hasAttribute('disabled')).toBe(true)
  })
})

describe('Criar anúncio no canal e importar (MKT-00e1 CA 12, 13 e 3)', () => {
  it('mostra o link de criar com a frase de volta, só com https', async () => {
    mockData([account()], page([listing()]))
    await renderPage()
    const link = screen.getByRole('link', { name: /Criar anúncio no Canal Teste \(abre em outra aba\)/ })
    expect(link.getAttribute('href')).toBe('https://canal.example.com/anunciar')
    expect(link.getAttribute('target')).toBe('_blank')
    expect(link.getAttribute('rel')).toBe('noopener noreferrer')
    expect(screen.getByText("Depois de criar, volte aqui: o anúncio aparece na próxima importação ou em 'Importar anúncios de novo'.")).toBeTruthy()
  })

  it('endereço de criar que não é https some', async () => {
    mockData([account()], page([listing()], { createListingUrl: 'http://canal.example.com/anunciar' }))
    await renderPage()
    expect(screen.queryByRole('link', { name: /Criar anúncio/ })).toBeNull()
  })

  it('conta pausada: lista em leitura e o botão fica indisponível com o motivo', async () => {
    mockData([account({ status: 'Paused' })], page([listing()], { accountStatus: 'Paused', importBlockedReason: 'A conta está pausada. Retome a conta para importar os anúncios.' }))
    await renderPage()
    expect(screen.getAllByText('Mesa de jantar').length).toBeGreaterThan(0)
    expect(screen.getByRole('button', { name: 'Importar anúncios de novo' }).hasAttribute('disabled')).toBe(true)
    expect(screen.getByText('A conta está pausada. Retome a conta para importar os anúncios.')).toBeTruthy()
  })

  it('sem marketplaces.edit não há botão de importar', async () => {
    mockData([account()], page([listing()]))
    await renderPage(() => <ChannelListingsPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: /Importar anúncios/ })).toBeNull()
  })

  it('"Importar anúncios de novo" pede a importação da conta', async () => {
    vi.mocked(api.importChannelListings).mockResolvedValue({ outcome: 'Created' } as never)
    mockData([account()], page([listing()]))
    await renderPage()
    fireEvent.click(screen.getByRole('button', { name: 'Importar anúncios de novo' }))
    await waitFor(() => expect(api.importChannelListings).toHaveBeenCalledWith('acc-1'))
  })

  it('sem importação ainda o botão se chama "Importar anúncios"', async () => {
    mockData([account()], page([], { lastImportAt: null }))
    await renderPage()
    expect(within(document.body).getAllByRole('button', { name: /^Importar anúncios/ }).length).toBeGreaterThan(0)
    expect(screen.getByText('Nenhuma importação ainda.')).toBeTruthy()
  })
})
