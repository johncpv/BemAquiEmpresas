import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { AccountPriceDto, ChannelAccountDetail, HeldPricePageDto, PricePreviewDto, PublishedPriceLineDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { channelChoices } from '@/pages/catalog/price-lists'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { heldPeakNote, heldPhrase, parseDropLimit, PRICE, previewPeakNote, priceActions, priceLook } from './price'
import { HeldPricesSection, PublishedPriceBlock, PublishPriceSwitch } from './PublishedPrice'
import { STOCK } from './stock'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelAccountPrice: vi.fn(),
  useGetChannelPricePreview: vi.fn(),
  useGetChannelListingPublishedPrice: vi.fn(),
  useListChannelHeldPrices: vi.fn(),
  setChannelPublishPrice: vi.fn(),
  setChannelAccountPriceList: vi.fn(),
  approveChannelHeldPrices: vi.fn(),
  resendChannelLinkPrice: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
  notifyError: vi.fn(),
}))

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, hidden: false, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: false, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, isFetching: false, data, refetch: vi.fn(), ...over }) as never
// O Intl separa "R$" do número com espaço não separável.
const plain = (text: string | null) => (text ?? '').replace(/ /g, ' ')

const detail = (over: Partial<ChannelAccountDetail> = {}): ChannelAccountDetail => ({
  id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', nickname: 'Loja Teste', label: null, status: 'Connected', statusReason: null,
  channelReleased: true, connectedAt: '2026-12-01T12:00:00Z', pausedAt: null, importOrdersEnabled: true, publishStockEnabled: false, publishPriceEnabled: false,
  storeId: null, storeName: null, stockLocationId: 'loc-1', stockLocationName: 'Local principal', emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7,
  safetyStockUnits: 0, publishStockAwaitingApproval: false, ...over,
})
const price = (over: Partial<AccountPriceDto> = {}): AccountPriceDto => ({
  priceListId: 'pl-1', priceListName: 'Canal 10%', priceListMissing: false, options: [{ id: 'pl-1', name: 'Canal 10%', isDefault: false }, { id: 'pl-0', name: 'Balcão', isDefault: true }],
  publishPriceEnabled: false, priceDropLimitPercent: 20, priceDropLimitCeiling: 90, publishBatchLimit: 200, canApprove: false, version: 3, ...over,
})
const preview = (over: Partial<PricePreviewDto> = {}): PricePreviewDto => ({
  previewId: 'pp-1', group: 'Drop', page: 1, pageSize: 20, total: 1, changed: 2, batchLimit: 200, dropsOverLimit: 1, canApprove: false,
  groups: [{ key: 'Drop', label: 'Caem', count: 1 }, { key: 'Rise', label: 'Sobem', count: 1 }, { key: 'BelowMinimum', label: 'Abaixo do mínimo, não serão atualizados', count: 5 }],
  items: [{ listingId: 'l-1', variationId: null, linkId: 'k-1', externalId: 'X1', title: 'Parafuso M6', variation: null, productCode: 'PAR-01', productName: 'Parafuso', channelPrice: 100, target: 70, minimum: 50, group: 'Drop', changePercent: -30 }],
  ...over,
})
const line = (over: Partial<PublishedPriceLineDto> = {}): PublishedPriceLineDto => ({
  listingId: 'l-1', variationId: null, variation: null, linkId: 'k-1', productId: 'p-1', productCode: 'PAR-01', productName: 'Parafuso', unitsPerSale: 2, published: 89.9,
  publishedAt: '2026-12-08T12:00:00Z', target: 68, minimum: 72, priceListName: 'Canal 10%', channelPrice: 89.9, state: 'BelowMinimum',
  message: 'O preço da tabela (R$ 68,00) está abaixo do mínimo (R$ 72,00). O canal continua com R$ 89,90.', heldCause: null, exercised: true, ...over,
})

async function renderPage(ui: () => ReactNode, actions: string[] = ['view', 'edit']) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={navigationOf(actions)}>{ui()}</NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

afterEach(() => vi.clearAllMocks())

describe('textos do preço publicado (MKT-00h)', () => {
  it('retido "De R$ 89,90 para R$ 61,00 (−32%)", chips com texto e o limite que não desliga', () => {
    expect(plain(heldPhrase(89.9, 61, -32))).toBe('De R$ 89,90 para R$ 61,00 (−32%)')
    expect(plain(heldPeakNote(100, 72) ?? '')).toBe('Quedas somadas nas últimas 24 h: o maior preço publicado foi R$ 100,00; no canal agora: R$ 72,00.')
    expect(heldPeakNote(null, 72)).toBeNull()
    expect(plain(previewPeakNote(100) ?? '')).toBe('Medida contra o maior preço publicado nas últimas 24 h: R$ 100,00.')
    expect(priceLook('BelowMinimum').label).toBe('Abaixo do mínimo, não atualizado')
    expect(priceLook('NoMinimum').label).toBe('Sem preço mínimo, não publicado')
    expect(priceLook('Rejected').label).toBe('Recusado pelo canal')
    expect(priceActions('NoMinimum')).toEqual({ seeList: false, minimum: 'set' })
    expect(parseDropLimit('20', 90)).toBe(20)
    expect(typeof parseDropLimit('0', 90)).toBe('string')
    expect(typeof parseDropLimit('91', 90)).toBe('string')
  })

  it('"Marketplace" só aparece nas tabelas com o módulo de canais liberado', () => {
    expect(channelChoices(false)).not.toContain('Marketplace')
    expect(channelChoices(true)).toContain('Marketplace')
    expect(channelChoices(false, 'Marketplace')).toContain('Marketplace')
  })
})

describe('chave "Enviar preço" (CA 4 e 7)', () => {
  it('sem tabela escolhida, a chave não liga e diz por quê', async () => {
    vi.mocked(api.useGetChannelAccountPrice).mockReturnValue(query(price({ priceListId: null, priceListName: null })))
    await renderPage(() => <dl><PublishPriceSwitch account={detail()} editable /></dl>)
    expect((screen.getByRole('switch', { name: STOCK.publishPrice }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText('Escolha a tabela de preço desta conta para poder ligar.')).not.toBeNull()
  })

  it('tabela desativada mostra o aviso', async () => {
    vi.mocked(api.useGetChannelAccountPrice).mockReturnValue(query(price({ priceListMissing: true })))
    await renderPage(() => <dl><PublishPriceSwitch account={detail()} editable /></dl>)
    expect(screen.getByRole('alert').textContent).toBe(PRICE.listMissing)
  })

  it('liga com a prévia vista e, se a prévia venceu, mostra a mensagem do servidor', async () => {
    vi.mocked(api.useGetChannelAccountPrice).mockReturnValue(query(price()))
    vi.mocked(api.useGetChannelPricePreview).mockReturnValue(query(preview()))
    vi.mocked(api.setChannelPublishPrice).mockRejectedValueOnce(new ApiError(409, { code: 'preview_stale', detail: 'Os preços mudaram desde a prévia. Confira de novo.' }))
      .mockResolvedValueOnce(price({ publishPriceEnabled: true, version: 4 }) as never)
    await renderPage(() => <dl><PublishPriceSwitch account={detail()} editable /></dl>)
    fireEvent.click(screen.getByRole('switch', { name: STOCK.publishPrice }))
    expect(plain(screen.getByLabelText('Totais da prévia').textContent)).toBe('1 caem · 1 sobem · 5 abaixo do mínimo, não serão atualizados')
    expect(screen.getByText(/fica retida até alguém aprovar/)).not.toBeNull()
    expect(plain(screen.getByText('Parafuso M6').closest('li')?.textContent ?? null)).toContain('R$ 70,00')
    fireEvent.click(screen.getByRole('button', { name: PRICE.turnOn }))
    expect(await screen.findByText('Os preços mudaram desde a prévia. Confira de novo.')).not.toBeNull()
    expect(api.setChannelPublishPrice).toHaveBeenCalledWith('acc-1', { enabled: true, previewId: 'pp-1', version: 3 })
    const again = screen.getByRole('button', { name: PRICE.turnOn }) as HTMLButtonElement
    await waitFor(() => expect(again.disabled).toBe(false))
    fireEvent.click(again)
    await waitFor(() => expect(api.setChannelPublishPrice).toHaveBeenCalledTimes(2))
  })
})

describe('preço no anúncio (CA 21)', () => {
  it('Publicado, Tabela da conta e Mínimo, o chip e a frase do caso', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line()]))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText(PRICE.published)).not.toBeNull()
    expect(screen.getByText(PRICE.target)).not.toBeNull()
    expect(screen.getAllByText(PRICE.minimum).length).toBeGreaterThan(0)
    expect(screen.getByText('Abaixo do mínimo, não atualizado')).not.toBeNull()
    expect(screen.getByText(/O canal continua com R\$ 89,90/)).not.toBeNull()
    expect(screen.getByRole('link', { name: PRICE.seeList })).not.toBeNull()
  })

  it('recusado pelo canal oferece "Reenviar preço"; erro tem "Tentar de novo"', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line({ state: 'Rejected', message: 'O canal não aceita esse preço.' })]))
    vi.mocked(api.resendChannelLinkPrice).mockResolvedValue(undefined as never)
    const { unmount } = await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" />)
    fireEvent.click(screen.getByRole('button', { name: PRICE.resend }))
    await waitFor(() => expect(api.resendChannelLinkPrice).toHaveBeenCalledWith('acc-1', 'k-1'))
    unmount()

    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query(undefined, { isError: true }))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText(PRICE.error)).not.toBeNull()
  })

  it('sem tabela na conta, convida a criar a tabela', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line({ state: 'Off', priceListName: null, target: null })]))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText(PRICE.noPriceList)).not.toBeNull()
    expect(screen.getByRole('link', { name: PRICE.createList })).not.toBeNull()
  })
})

describe('preços retidos (CA 17)', () => {
  const page = (over: Partial<HeldPricePageDto> = {}): HeldPricePageDto => ({
    total: 1, canApprove: true, latestHeldAt: '2026-12-09T12:00:00Z',
    items: [{ accountId: 'acc-1', accountName: 'Loja Teste', linkId: 'k-1', listingId: 'l-1', variationId: null, externalId: 'X1', title: 'Parafuso M6', published: 89.9, target: 61,
      changePercent: -32, minimum: 50, cause: 'PriceSweep', causeLabel: 'Conferência de preço', heldAt: '2026-12-09T12:00:00Z' }],
    ...over,
  })

  it('mostra "De R$ 89,90 para R$ 61,00 (−32%)" e aprova pelo vínculo', async () => {
    vi.mocked(api.useListChannelHeldPrices).mockReturnValue(query(page()))
    vi.mocked(api.approveChannelHeldPrices).mockResolvedValue({ count: 1 } as never)
    await renderPage(() => <HeldPricesSection />, ['view', 'approve'])
    expect(screen.getByText((_, el) => el?.tagName === 'P' && plain(el.textContent) === 'De R$ 89,90 para R$ 61,00 (−32%)')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Aprovar' }))
    await waitFor(() => expect(api.approveChannelHeldPrices).toHaveBeenCalledWith('acc-1', { items: [{ linkId: 'k-1', target: 61 }], all: false }))
  })

  it('vazio e erro', async () => {
    vi.mocked(api.useListChannelHeldPrices).mockReturnValue(query(page({ items: [], total: 0 })))
    const { unmount } = await renderPage(() => <HeldPricesSection />)
    expect(screen.getByText(PRICE.heldEmpty)).not.toBeNull()
    unmount()
    vi.mocked(api.useListChannelHeldPrices).mockReturnValue(query(undefined, { isError: true }))
    await renderPage(() => <HeldPricesSection />)
    expect(screen.getByText(PRICE.heldError)).not.toBeNull()
  })
})

describe('revisão de segurança (MKT-00h)', () => {
  const heldPage = (over: Partial<HeldPricePageDto['items'][number]> = {}): HeldPricePageDto => ({
    total: 1, canApprove: true, latestHeldAt: '2026-12-09T12:00:00Z',
    items: [{ accountId: 'acc-1', accountName: 'Loja Teste', linkId: 'k-1', listingId: 'l-1', variationId: null, externalId: 'X1', title: 'Parafuso M6', published: 100, target: 90,
      changePercent: -10, minimum: 50, cause: 'PriceSweep', causeLabel: 'Conferência de preço', heldAt: '2026-12-09T12:00:00Z', kind: 'Batch', fromPromotion: true, ...over }],
  })

  it('retido mostra o motivo e o selo Promoção; valor mudado (409 held_changed) mostra a mensagem do servidor', async () => {
    vi.mocked(api.useListChannelHeldPrices).mockReturnValue(query(heldPage()))
    vi.mocked(api.approveChannelHeldPrices).mockRejectedValueOnce(new ApiError(409, { code: 'held_changed', detail: 'O valor de um preço retido mudou desde que você abriu a lista. Recarregue e confira antes de decidir.' }))
    await renderPage(() => <HeldPricesSection />, ['view', 'approve'])
    expect(screen.getByText(/Lote acima do limite da conta/)).not.toBeNull()
    expect(screen.getByText(PRICE.promotion)).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Aprovar' }))
    await waitFor(() => expect(api.approveChannelHeldPrices).toHaveBeenCalledWith('acc-1', { items: [{ linkId: 'k-1', target: 90 }], all: false }))
    expect((await screen.findByRole('alert')).textContent).toContain('mudou desde que você abriu a lista')
  })

  it('descartado não oferece "Reenviar preço"', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line({ state: 'Discarded', message: 'Descartado em Retidos.' })]))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.queryByRole('button', { name: PRICE.resend })).toBeNull()
  })

  it('com a chave ligada, trocar a tabela mostra a prévia da tabela nova e confirma com "Trocar tabela" levando a prévia', async () => {
    vi.mocked(api.useGetChannelAccountPrice).mockReturnValue(query(price({ publishPriceEnabled: true })))
    vi.mocked(api.useGetChannelPricePreview).mockReturnValue(query(preview({ items: [{ ...preview().items[0]!, fromPromotion: true }] })))
    vi.mocked(api.setChannelAccountPriceList).mockResolvedValue(price({ publishPriceEnabled: true, priceListId: 'pl-0', version: 4 }) as never)
    await renderPage(() => <dl><PublishPriceSwitch account={detail({ publishPriceEnabled: true })} editable /></dl>)
    fireEvent.change(screen.getByLabelText(PRICE.priceList), { target: { value: 'pl-0' } })
    fireEvent.click(screen.getByRole('button', { name: PRICE.saveList }))
    expect(screen.getByText(PRICE.changeListText)).not.toBeNull()
    expect(api.useGetChannelPricePreview).toHaveBeenCalledWith('acc-1', expect.objectContaining({ priceListId: 'pl-0' }))
    expect(screen.getByText(PRICE.promotion)).not.toBeNull()
    expect(api.setChannelAccountPriceList).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: PRICE.changeList }))
    await waitFor(() => expect(api.setChannelAccountPriceList).toHaveBeenCalledWith('acc-1', { priceListId: 'pl-0', version: 3, previewId: 'pp-1' }))
  })

  it('o limite de queda nunca passa de 90%', () => {
    expect(typeof parseDropLimit('95', 99)).toBe('string')
    expect(parseDropLimit('90', 99)).toBe(90)
  })
})
