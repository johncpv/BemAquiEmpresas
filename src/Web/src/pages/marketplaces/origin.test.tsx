import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountDetail, PublishedPriceLineDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { needsOriginChoice, originError, STOCK_ORIGIN } from './origin'
import { PRICE } from './price'
import { PublishedPriceBlock } from './PublishedPrice'
import { StockOriginField } from './StockOrigin'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelListingPublishedPrice: vi.fn(),
  updateChannelAccountStockOrigin: vi.fn(),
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

const detail = (over: Partial<ChannelAccountDetail> = {}): ChannelAccountDetail => ({
  id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', nickname: 'Loja Teste', label: null, status: 'Connected', statusReason: null,
  channelReleased: true, connectedAt: '2026-12-01T12:00:00Z', pausedAt: null, importOrdersEnabled: true, publishStockEnabled: true, publishPriceEnabled: false,
  storeId: null, storeName: null, stockLocationId: 'loc-1', stockLocationName: 'Local principal', emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7,
  safetyStockUnits: 0, publishStockAwaitingApproval: false, stockOriginSupported: true, hasStockByOrigin: true, stockOriginId: null, ...over,
})

const automation = 'O canal controla o preço deste anúncio. Desligue a automatização de preço lá para o sistema voltar a atualizar.'
const line = (over: Partial<PublishedPriceLineDto> = {}): PublishedPriceLineDto => ({
  listingId: 'l-1', variationId: null, variation: null, linkId: 'k-1', productId: 'p-1', productCode: 'PAR-01', productName: 'Parafuso', unitsPerSale: 1, published: 89.9,
  publishedAt: '2026-12-08T12:00:00Z', target: 79.9, minimum: 72, priceListName: 'Canal 10%', channelPrice: 89.9, state: 'Rejected', message: automation, heldCause: null,
  exercised: true, ...over,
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

describe('origem do estoque no canal (MKT-01d)', () => {
  it('confere a origem digitada: vazio tira a escolha, só dígitos até 20', () => {
    expect(originError('')).toBeNull()
    expect(originError(' 55501 ')).toBeNull()
    expect(originError('55a01')).not.toBeNull()
    expect(originError('123456789012345678901')).not.toBeNull()
    expect(STOCK_ORIGIN.label('Canal Teste')).toBe('Origem do estoque no Canal Teste')
  })

  it('a faixa do anúncio só aparece com a recusa por falta da origem', () => {
    expect(needsOriginChoice([{ rejectCode: 'stock_origin_required' }, { rejectCode: null }])).toBe(true)
    expect(needsOriginChoice([{ rejectCode: 'stock_origin_not_found' }, { rejectCode: 'listing_paused' }])).toBe(false)
    expect(needsOriginChoice(undefined)).toBe(false)
  })

  it('só aparece com anúncio de estoque por origem, com o nome do canal da conta e a dica', async () => {
    const { unmount } = await renderPage(() => <div><StockOriginField account={detail({ hasStockByOrigin: false })} editable /></div>)
    expect(screen.queryByText(STOCK_ORIGIN.label('Canal Teste'))).toBeNull()
    unmount()

    await renderPage(() => <StockOriginField account={detail()} editable />)
    expect(screen.getByRole('form', { name: STOCK_ORIGIN.label('Canal Teste') })).not.toBeNull()
    expect(screen.getByText(STOCK_ORIGIN.empty)).not.toBeNull()
  })

  it('salva a origem com a versão lida e mostra o erro do servidor no campo', async () => {
    vi.mocked(api.updateChannelAccountStockOrigin).mockResolvedValueOnce(detail({ stockOriginId: '55501', version: 8 }))
    await renderPage(() => <StockOriginField account={detail()} editable />)
    fireEvent.change(screen.getByLabelText(STOCK_ORIGIN.field), { target: { value: '55501' } })
    fireEvent.click(screen.getByRole('button', { name: STOCK_ORIGIN.save }))
    await waitFor(() => expect(api.updateChannelAccountStockOrigin).toHaveBeenCalledWith('acc-1', { stockOriginId: '55501', version: 7 }))

    vi.mocked(api.updateChannelAccountStockOrigin).mockRejectedValueOnce(
      new ApiError(422, { code: 'validation', detail: 'Confira a origem do estoque.', errors: { stockOriginId: ['Use o número da origem como aparece no Canal Teste.'] } }))
    fireEvent.change(screen.getByLabelText(STOCK_ORIGIN.field), { target: { value: '99999' } })
    fireEvent.click(screen.getByRole('button', { name: STOCK_ORIGIN.save }))
    expect(await screen.findByText('Use o número da origem como aparece no Canal Teste.')).not.toBeNull()
  })

  it('origem fora da forma não chama o servidor', async () => {
    await renderPage(() => <StockOriginField account={detail()} editable />)
    fireEvent.change(screen.getByLabelText(STOCK_ORIGIN.field), { target: { value: 'abc' } })
    fireEvent.click(screen.getByRole('button', { name: STOCK_ORIGIN.save }))
    expect(await screen.findByText('Use só os números da origem, como aparecem no canal.')).not.toBeNull()
    expect(api.updateChannelAccountStockOrigin).not.toHaveBeenCalled()
  })
})

describe('preço recusado pelo canal (MKT-01d)', () => {
  it('mostra o chip, o motivo, os três valores e o próximo passo "Abrir o anúncio no {canal}"', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line()]))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" channelUrl="https://produto.exemplo.com.br/MLB-1" channelName="Canal Teste" />)
    expect(screen.getAllByText('Recusado pelo canal').length).toBeGreaterThan(0)
    expect(screen.getByText(automation)).not.toBeNull()
    for (const label of [PRICE.published, PRICE.target, PRICE.minimum]) expect(screen.getByText(label)).not.toBeNull()
    const open = screen.getByRole('link', { name: STOCK_ORIGIN.openListing('Canal Teste') })
    expect(open.getAttribute('target')).toBe('_blank')
    expect(open.getAttribute('rel')).toContain('noopener')
    expect(screen.getByRole('button', { name: PRICE.resend })).not.toBeNull()
  })

  it('sem endereço seguro do anúncio, não oferece o link', async () => {
    vi.mocked(api.useGetChannelListingPublishedPrice).mockReturnValue(query([line()]))
    await renderPage(() => <PublishedPriceBlock accountId="acc-1" listingId="l-1" channelUrl="javascript:alert(1)" channelName="Canal Teste" />)
    expect(screen.queryByRole('link', { name: STOCK_ORIGIN.openListing('Canal Teste') })).toBeNull()
  })
})
