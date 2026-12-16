import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ListingDto, ListingLinkDto, ListingsPageDto, SuggestionPreviewRow } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelListingsPage } from './ChannelListingsPage'
import { ChannelsStartPage } from './ChannelsStartPage'
import { CopyCodeAction } from './CopyCodeAction'
import { LinkBatchPanel } from './LinkBatchPanel'
import { LinkPanel } from './LinkPanel'
import { batchMessage, copyHint, initialTab, markAll, nextPendingTab, preselected, sheetFileError, unitsError, weightPhrase } from './links'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useListChannelListings: vi.fn(),
  useGetChannelLinkSummary: vi.fn(),
  useSearchChannelLinkProducts: vi.fn(),
  linkChannelListing: vi.fn(),
  previewChannelLinkSuggestions: vi.fn(),
  applyChannelLinkSuggestions: vi.fn(),
  undoChannelLinkBatch: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
  useListHeldChannelListingRequests: () => ({ data: [] }),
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
const link = (over: Partial<ListingLinkDto> = {}): ListingLinkDto => ({
  id: 'k-1', productId: 'p-1', productCode: 'MESA-01', productName: 'Mesa de jantar', productActive: true, isKit: false, unitsPerSale: 1, status: 'Confirmed', source: 'Manual',
  reason: null, issueKind: null, issue: null, version: 7, kitComponents: [], ...over,
})
const listing = (over: Partial<ListingDto> = {}): ListingDto => ({
  id: 'l-1', externalId: 'L1', title: 'Mesa de jantar', sellerSku: 'SKU-1', barcode: null, status: 'Active', fulfillment: 'Seller', isCatalog: false, hasVariations: false,
  channelPrice: 100, channelQuantity: 3, url: null, isNew: false, removed: false, removedAt: null, variations: [], link: null, soldUnits30d: null, soldAmount30d: null, stockByOrigin: false, ...over,
})
const counts = (unlinked = 0, suggested = 0, linked = 0, withIssue = 0) => ({ unlinked, suggested, linked, withIssue })
const page = (items: ListingDto[], header: Partial<ListingsPageDto['header']> = {}): ListingsPageDto => ({
  items, page: 1, pageSize: 20, total: items.length,
  header: {
    accountId: 'acc-1', channelName: 'Canal Teste', accountName: 'Loja Teste', accountStatus: 'Connected', channelReleased: true, lastImportAt: '2026-12-05T11:12:00Z', importing: false,
    importedSoFar: 0, newCount: 0, activeTotal: items.length, createListingUrl: null, importBlockedReason: null, linkCounts: counts(items.length), unlinkedWeight: null,
    linkReadOnlyReason: null, ...header,
  },
})

const navigationOf = (actions: string[]): NavigationValue => {
  const modules: PermissionModule[] = [{ code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' }]
  return { ...buildNavigation(modules, true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} }
}
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

async function renderPage(ui: () => ReactNode = () => <ChannelListingsPage />, nav = navigationOf(['view', 'edit'])) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild ?? document.querySelector('[role=dialog]')).not.toBeNull())
  return rendered
}

function mockList(data: ListingsPageDto | undefined, over: Record<string, unknown> = {}) {
  vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
  vi.mocked(api.useListChannelListings).mockReturnValue(query(data, over))
}

const row = (over: Partial<SuggestionPreviewRow> = {}): SuggestionPreviewRow => ({
  linkId: 'k-1', listingId: 'l-1', variationId: null, title: 'Mesa de jantar', variationLabel: null, listingSku: 'MESA-01', productId: 'p-1', productCode: 'MESA-01',
  productName: 'Mesa de jantar', source: 'SkuMatch', reason: 'SKU igual', preselected: true, conflict: null, version: 7, ...over,
})

afterEach(() => {
  vi.clearAllMocks()
  window.matchMedia = ((q: string) => ({ matches: false, media: q, addEventListener: () => {}, removeEventListener: () => {} })) as never
})

describe('regras de tela do vínculo (MKT-00e2)', () => {
  it('abre na primeira aba com contagem; a URL manda; sem nada, "Sem vínculo" (CA 20)', () => {
    expect(initialTab(counts(0, 5, 2))).toBe('suggested')
    expect(initialTab(counts(3, 5))).toBe('unlinked')
    expect(initialTab(counts(0, 0, 0, 1))).toBe('issues')
    expect(initialTab(counts(), 'linked')).toBe('linked')
    expect(initialTab(counts(), 'qualquer')).toBe('unlinked')
    expect(nextPendingTab(counts(0, 2, 9), 'unlinked')?.label).toBe('Sugestão de vínculo')
    expect(nextPendingTab(counts(0, 0, 9), 'unlinked')).toBeNull()
  })

  it('o peso dos sem vínculo só aparece com dado de venda (CA 17)', () => {
    expect(weightPhrase({ listings: 21, percent: 34 })).toBe('21 anúncios sem vínculo respondem por 34% das suas vendas')
    expect(weightPhrase({ listings: 1, percent: 5 })).toBe('1 anúncio sem vínculo responde por 5% das suas vendas')
    expect(weightPhrase(null)).toBeNull()
  })

  it('quantidade por unidade vendida: só inteiro de 1 ao teto (CA 11, S-4)', () => {
    expect(unitsError('6')).toBeNull()
    expect(unitsError(' 12 ')).toBeNull()
    for (const bad of ['0', '-1', '0,5', '1,5', '1.5', 'abc', '', '1001', '1e3']) expect(unitsError(bad)).toBe('Informe um número inteiro a partir de 1')
  })

  it('"Quase igual: confira" e conflito nunca vêm marcados, nem em "Marcar todas" (CA 5 e 7)', () => {
    const rows = [row(), row({ linkId: 'k-2', source: 'SkuNormalized', reason: 'Quase igual: confira', preselected: false }), row({ linkId: null, conflict: 'Produto inativo', preselected: false })]
    expect([...preselected(rows)]).toEqual(['k-1'])
    expect([...markAll(rows)]).toEqual(['k-1'])
  })

  it('resultado do lote para o aria-live e a planilha conferida antes de enviar (CA 8 e 16)', () => {
    expect(batchMessage(87, 3)).toBe('87 anúncios vinculados. 3 não puderam ser vinculados: ver motivos')
    expect(batchMessage(1, 0)).toBe('1 anúncio vinculado.')
    expect(sheetFileError({ name: 'vinculos.csv', size: 10, type: 'text/csv' })).toContain('.xlsx')
    expect(sheetFileError({ name: 'vinculos.xlsx', size: 3 * 1024 * 1024, type: '' })).toContain('2 MB')
    expect(sheetFileError({ name: 'vinculos.xlsx', size: 1000, type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' })).toBeNull()
  })
})

describe('abas e linhas (CA 12, 17, 20 e 21)', () => {
  it('quatro abas com contagem; abre na primeira com contagem e pede a lista daquela aba', async () => {
    mockList(page([listing({ link: link({ status: 'Suggested', source: 'SkuNormalized', reason: 'Quase igual: confira' }) })], { linkCounts: counts(0, 4, 2, 1) }))
    await renderPage()
    const tabs = within(screen.getByRole('tablist', { name: 'Vínculo dos anúncios' })).getAllByRole('tab')
    expect(tabs.map((t) => t.textContent)).toEqual(['Sem vínculo (0)', 'Sugestão de vínculo (4)', 'Vinculados (2)', 'Com erro (1)'])
    await waitFor(() => expect(vi.mocked(api.useListChannelListings).mock.calls.some((c) => c[1]?.tab === 'suggested')).toBe(true))
    expect(screen.getAllByText('Quase igual: confira').length).toBeGreaterThan(0)
  })

  it('kit, centro do canal, pendência e a quantidade de vendas', async () => {
    mockList(page([
      listing({ fulfillment: 'Channel', soldUnits30d: 24, link: link({ isKit: true, unitsPerSale: 6 }) }),
      listing({ id: 'l-2', externalId: 'L2', title: 'Cadeira', link: link({ id: 'k-2', issue: 'Produto vinculado está inativo', issueKind: 'product_inactive' }) }),
    ], { linkCounts: counts(1, 0, 1, 1), unlinkedWeight: { listings: 1, percent: 34 } }))
    const { container } = await renderPage()
    expect(screen.getAllByText('Kit').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Enviado pelo canal').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Produto vinculado está inativo').length).toBeGreaterThan(0)
    expect(screen.getByText('1 anúncio sem vínculo responde por 34% das suas vendas')).toBeTruthy()
    expect(container.textContent).toContain('Vendidos em 30 dias')
    expect(screen.getAllByRole('button', { name: 'Trocar vínculo de Cadeira' }).length).toBeGreaterThan(0)
  })

  it('aba vazia tem mensagem positiva e leva à próxima aba com pendência', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    vi.mocked(api.useListChannelListings).mockReturnValue(query(page([], { linkCounts: counts(0, 3, 5) })))
    await renderPage()
    expect(screen.getByText('Nenhuma sugestão esperando a sua conferência.')).toBeTruthy()
  })

  it('conta pausada deixa tudo em leitura, com o motivo; sem edit, nada de vincular', async () => {
    mockList(page([listing()], { accountStatus: 'Paused', linkReadOnlyReason: 'A conta está pausada. Retome a conta para vincular os anúncios.', linkCounts: counts(1, 2) }))
    await renderPage()
    expect(screen.getByText(/A conta está pausada. Retome a conta para vincular os anúncios./)).toBeTruthy()
    expect(screen.queryByRole('button', { name: /^Vincular Mesa/ })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Vincular sugestões' })).toBeNull()
    mockList(page([listing()], { linkCounts: counts(1, 2) }))
    await renderPage(() => <ChannelListingsPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Vincular sugestões' })).toBeNull()
  })

  it('a 400 px as linhas viram cartões e o lote e a planilha ficam "Disponível no computador"', async () => {
    window.matchMedia = ((q: string) => ({ matches: q.includes('max-width'), media: q, addEventListener: () => {}, removeEventListener: () => {} })) as never
    mockList(page([listing()], { linkCounts: counts(1, 2) }))
    const { container } = await renderPage()
    expect(screen.getByText(/Disponível no computador/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Vincular sugestões' })).toBeNull()
    expect(container.querySelector('ul.md\\:hidden li')).not.toBeNull()
  })

  it('erro: "Não foi possível carregar os vínculos" com "Tentar de novo"', async () => {
    const refetch = vi.fn()
    mockList(undefined, { isError: true, refetch })
    await renderPage()
    expect(screen.getByText('Não foi possível carregar os vínculos')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })
})

describe('painel de vínculo (CA 10, 11, 12 e 19)', () => {
  it('busca o produto, confere a quantidade e vincula com o texto digitado', async () => {
    vi.mocked(api.useSearchChannelLinkProducts).mockReturnValue(query([
      { productId: 'p-9', code: 'KIT-01', name: 'Kit motor', isKit: true, linkedListings: 0, kitComponents: [{ code: 'MOT', name: 'Motor', quantity: 1 }, { code: 'CTL', name: 'Controle', quantity: 2 }] },
    ]))
    vi.mocked(api.linkChannelListing).mockResolvedValue(link() as never)
    const onDone = vi.fn()
    await renderPage(() => <LinkPanel accountId="acc-1" target={{ listing: listing() }} channelName="Canal Teste" onOpenChange={() => undefined} onDone={onDone} />)
    fireEvent.change(screen.getByLabelText(/Produto \(código/), { target: { value: 'KIT' } })
    fireEvent.click(screen.getByRole('button', { name: 'Buscar produto' }))
    fireEvent.click(await screen.findByRole('button', { name: /KIT-01/ }))
    expect(screen.getByText('Cada venda baixa:')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Copiar o código para o SKU do anúncio' })).toBeTruthy()
    const units = screen.getByRole('textbox', { name: 'Quantidade por unidade vendida' })
    fireEvent.change(units, { target: { value: '1,5' } })
    expect(screen.getByText('Informe um número inteiro a partir de 1')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Vincular' }).hasAttribute('disabled')).toBe(true)
    fireEvent.change(units, { target: { value: '6' } })
    fireEvent.click(screen.getByRole('button', { name: 'Vincular' }))
    await waitFor(() => expect(api.linkChannelListing).toHaveBeenCalledWith('acc-1', { listingId: 'l-1', variationId: null, productId: 'p-9', unitsPerSale: '6' }))
    expect(onDone).toHaveBeenCalledWith('Anúncio vinculado')
  })

  it('"Copiar o código para o SKU do anúncio" copia e explica onde colar', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.assign(navigator, { clipboard: { writeText } })
    await renderPage(() => <CopyCodeAction code="MESA-01" channelName="Canal Teste" />)
    fireEvent.click(screen.getByRole('button', { name: 'Copiar o código para o SKU do anúncio' }))
    await waitFor(() => expect(writeText).toHaveBeenCalledWith('MESA-01'))
    expect(await screen.findByText(copyHint('Canal Teste'), { exact: false })).toBeTruthy()
  })
})

describe('lote de sugestões (CA 7, 8 e 9)', () => {
  it('exatas marcadas, "Quase igual" desmarcada, conflito sem caixa; resultado em aria-live com "Desfazer"', async () => {
    vi.mocked(api.previewChannelLinkSuggestions).mockResolvedValue({
      rows: [row(), row({ linkId: 'k-2', listingId: 'l-2', title: 'Cadeira', source: 'SkuNormalized', reason: 'Quase igual: confira', preselected: false }),
        row({ linkId: null, listingId: 'l-3', title: 'Banco', conflict: 'Produto inativo', preselected: false })],
      exact: 1, near: 1, conflicts: 1, maxBatchItems: 500,
    })
    vi.mocked(api.applyChannelLinkSuggestions).mockResolvedValue({
      batchId: 'b-1', linked: 1, failed: [{ listingId: 'l-9', variationId: null, title: 'Mesa', reason: 'Produto inativo. Escolha um produto ativo.' }], undoUntil: new Date(Date.now() + 600000).toISOString(),
    })
    vi.mocked(api.undoChannelLinkBatch).mockResolvedValue({ reverted: 1 })
    await renderPage(() => <LinkBatchPanel accountId="acc-1" open onOpenChange={() => undefined} onChanged={() => undefined} onShowUnlinked={() => undefined} />)
    const boxes = await screen.findAllByRole('checkbox')
    expect(boxes).toHaveLength(2)
    expect((boxes[0] as HTMLInputElement).checked).toBe(true)
    expect((boxes[1] as HTMLInputElement).checked).toBe(false)
    expect(screen.getByText('Produto inativo')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Marcar todas' }))
    expect((boxes[1] as HTMLInputElement).checked).toBe(false)
    fireEvent.click(screen.getByRole('button', { name: 'Vincular 1 anúncio' }))
    await waitFor(() => expect(api.applyChannelLinkSuggestions).toHaveBeenCalledWith('acc-1', { linkIds: ['k-1'], versions: [7] }))
    const live = await screen.findByRole('status')
    expect(live.getAttribute('aria-live')).toBe('polite')
    expect(live.textContent).toBe('1 anúncio vinculado. 1 não pôde ser vinculado: ver motivos')
    expect(screen.getByRole('button', { name: 'Ver anúncios sem vínculo' })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Desfazer' }))
    await waitFor(() => expect(api.undoChannelLinkBatch).toHaveBeenCalledWith('acc-1', 'b-1'))
  })
})

describe('Primeiros passos, passo 2 (CA 17 e 22)', () => {
  it('mostra as contagens, o peso e "Ver sugestões"', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    vi.mocked(api.useGetChannelLinkSummary).mockReturnValue(query({ counts: counts(21, 5, 40, 1), weight: { listings: 21, percent: 34 }, suggestionsAccountId: 'acc-1', unlinkedAccountId: 'acc-1' }))
    await renderPage(() => <ChannelsStartPage />)
    expect(screen.getByText('2 Vincular os anúncios')).toBeTruthy()
    expect(screen.getByText('21 anúncios sem vínculo respondem por 34% das suas vendas')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver sugestões' })).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver anúncios sem vínculo' })).toBeTruthy()
  })
})
