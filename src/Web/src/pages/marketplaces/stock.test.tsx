import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountDetail, PublishedStockLineDto, StockPreviewDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ImportOrdersSwitch } from './ChannelAccountPage'
import { PublishedStockBlock, PublishPriceSwitch, PublishStockSwitch, StockParameters } from './PublishedStock'
import { previewTotals, readAtPhrase, safetyError, STOCK, stockColumn, stockFormula, stockLook } from './stock'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelListingPublishedStock: vi.fn(),
  useGetChannelStockPreview: vi.fn(),
  useListChannelSafetyStockOverrides: vi.fn(() => ({ isPending: false, isError: false, data: [], refetch: vi.fn() })),
  useSearchChannelLinkProducts: vi.fn(() => ({ data: undefined })),
  useChannelAccountOptions: vi.fn(() => ({ data: { stores: [], stockLocations: [] } })),
  setChannelAccountPublishStock: vi.fn(),
  approveChannelAccountPublishStock: vi.fn(),
  setChannelAccountImportOrders: vi.fn(),
  updateChannelAccountStockParameters: vi.fn(),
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
  channelReleased: true, connectedAt: '2026-12-01T12:00:00Z', pausedAt: null, importOrdersEnabled: true, publishStockEnabled: false, publishPriceEnabled: false,
  storeId: null, storeName: null, stockLocationId: 'loc-1', stockLocationName: 'Local principal', emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7,
  safetyStockUnits: 0, publishStockAwaitingApproval: false, ...over,
})
const line = (over: Partial<PublishedStockLineDto> = {}): PublishedStockLineDto => ({
  listingId: 'l-1', variationId: null, variation: null, linkId: 'k-1', linkVersion: 1, productId: 'p-1', productCode: 'PAR-01', productName: 'Parafuso', isKit: false,
  onHand: 14, reserved: 4, available: 10, safety: 2, unitsPerSale: 1, target: 8, channelQuantity: 5, channelQuantityRead: true, state: 'WouldPublish', reason: null,
  limitingCode: null, limitingName: null, limitingAvailable: null, publishStock: true, exercised: true, ...over,
})
const preview = (over: Partial<StockPreviewDto> = {}): StockPreviewDto => ({
  previewId: 'pv-1', readAt: '2026-12-08T17:10:00Z', group: 'ToZero', page: 1, pageSize: 20, total: 1, toSend: 3, batchLimit: 200, needsApproval: false, changed: 0,
  groups: [{ key: 'ToZero', label: 'Vão a zero', count: 2 }, { key: 'DropHalf', label: '', count: 0 }, { key: 'Rise', label: '', count: 1 }, { key: 'Same', label: '', count: 0 }],
  items: [{ listingId: 'l-1', variationId: null, linkId: 'k-1', externalId: 'MLB1', title: 'Parafuso M6', variation: null, productCode: 'PAR-01', productName: 'Parafuso', isKit: false, channelQuantity: 5, channelQuantityRead: true, target: 0, excludedReason: null }],
  ...over,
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

describe('textos do estoque publicado (CA 12, 14 e 20)', () => {
  it('a conta feita, a coluna e o kit', () => {
    expect(stockFormula(line())).toBe('Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal')
    expect(stockFormula(line({ available: 20, onHand: 20, reserved: 0, safety: 0, unitsPerSale: 6, target: 3 }))).toContain('÷ 6 por venda = 3 no canal')
    expect(stockColumn(line())).toBe('8 no canal · 10 disponíveis')
    expect(stockColumn(line({ state: 'Unlinked' }))).toBe('—')
  })

  it('os totais no topo e a hora da leitura', () => {
    expect(previewTotals([{ key: 'ToZero', count: 37 }, { key: 'DropHalf', count: 12 }, { key: 'Rise', count: 45 }, { key: 'Same', count: 210 }]))
      .toBe('37 vão a zero · 12 caem mais da metade · 45 sobem · 210 ficam iguais')
    expect(readAtPhrase('2026-12-08T17:10:00Z', new Date('2026-12-08T18:00:00Z'))).toBe('Quantidades do canal lidas hoje às 14h10')
  })

  it('a reserva é só inteiro, 0 ou mais; o chip tem texto', () => {
    expect(safetyError('2')).toBeNull()
    expect(safetyError('1,5')).not.toBeNull()
    expect(safetyError('-1')).not.toBeNull()
    expect(stockLook('WouldPublish').label).toBe('Seria publicado')
  })
})

describe('chaves da aba Parâmetros (CA 8 a 10)', () => {
  it('"Enviar preço" desabilitada com "Chega com o preço publicado"', async () => {
    await renderPage(() => <dl><PublishPriceSwitch account={detail()} /></dl>)
    expect((screen.getByRole('switch', { name: STOCK.publishPrice }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText(STOCK.priceLater)).not.toBeNull()
  })

  it('sem "Importar pedidos", "Enviar estoque" não liga e diz por quê', async () => {
    await renderPage(() => <dl><PublishStockSwitch account={detail({ importOrdersEnabled: false })} editable /></dl>)
    expect((screen.getByRole('switch', { name: STOCK.publishStock }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText(/Ligue 'Importar pedidos' antes/)).not.toBeNull()
  })

  it('desligar "Importar pedidos" com o estoque ligado confirma "Isto também desliga"', async () => {
    vi.mocked(api.setChannelAccountImportOrders).mockResolvedValue(detail({ importOrdersEnabled: false }) as never)
    await renderPage(() => <dl><ImportOrdersSwitch account={detail({ publishStockEnabled: true })} editable /></dl>)
    fireEvent.click(screen.getByRole('switch', { name: 'Importar pedidos' }))
    expect(await screen.findByText(STOCK.alsoTurnsOffStock)).not.toBeNull()
    expect(api.setChannelAccountImportOrders).not.toHaveBeenCalled()
  })
})

describe('ligar "Enviar estoque" (CA 12 a 15)', () => {
  const open = async () => {
    vi.mocked(api.useGetChannelStockPreview).mockReturnValue(query(preview()))
    await renderPage(() => <dl><PublishStockSwitch account={detail()} editable /></dl>)
    fireEvent.click(screen.getByRole('switch', { name: STOCK.publishStock }))
    return screen.findByRole('button', { name: STOCK.turnOn })
  }

  it('mostra os totais, a leitura e só habilita depois da pergunta e da escolha dos que vão a zero', async () => {
    const turnOn = await open()
    expect(screen.getByLabelText('Totais da prévia').textContent).toBe('2 vão a zero · 0 caem mais da metade · 1 sobem · 0 ficam iguais')
    expect(screen.getByText(/Quantidades do canal lidas/)).not.toBeNull()
    expect((turnOn as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByLabelText('Não'))
    expect((turnOn as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByLabelText('Deixar estes 2 fora por enquanto'))
    expect((turnOn as HTMLButtonElement).disabled).toBe(false)
    vi.mocked(api.setChannelAccountPublishStock).mockResolvedValue(detail({ publishStockEnabled: true, version: 8 }) as never)
    fireEvent.click(turnOn)
    await waitFor(() => expect(api.setChannelAccountPublishStock).toHaveBeenCalledWith('acc-1',
      { enabled: true, previewId: 'pv-1', zeroDecision: 'Hold', otherSystem: 'No', understood: false, version: 7 }))
  })

  it('"Zerar estes N anúncios" segue com Zero', async () => {
    const turnOn = await open()
    fireEvent.click(screen.getByLabelText('Sim, já desliguei'))
    fireEvent.click(screen.getByLabelText('Zerar estes 2 anúncios'))
    vi.mocked(api.setChannelAccountPublishStock).mockResolvedValue(detail({ publishStockEnabled: true, version: 8 }) as never)
    fireEvent.click(turnOn)
    await waitFor(() => expect(api.setChannelAccountPublishStock).toHaveBeenCalledWith('acc-1', expect.objectContaining({ zeroDecision: 'Zero', otherSystem: 'YesDisabled' })))
  })

  it('"Não sei" explica o risco e exige "Entendi"', async () => {
    const turnOn = await open()
    fireEvent.click(screen.getByLabelText('Não sei'))
    fireEvent.click(screen.getByLabelText('Zerar estes 2 anúncios'))
    expect(screen.getByText(STOCK.otherSystemRisk)).not.toBeNull()
    expect((turnOn as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByLabelText(STOCK.understood))
    expect((turnOn as HTMLButtonElement).disabled).toBe(false)
  })

  it('quem aprova vê a escolha de quem pediu e aprova com ela', async () => {
    vi.mocked(api.useGetChannelStockPreview).mockReturnValue(query(preview({ requestedZeroDecision: 'Hold' })))
    vi.mocked(api.approveChannelAccountPublishStock).mockResolvedValue(detail({ publishStockEnabled: true, version: 8 }) as never)
    await renderPage(() => <dl><PublishStockSwitch account={detail({ publishStockAwaitingApproval: true, otherSystemUpdatesStock: 'No' })} editable={false} /></dl>, ['view', 'approve'])
    fireEvent.click(screen.getByRole('button', { name: STOCK.approve }))
    const approve = await screen.findAllByRole('button', { name: STOCK.approve })
    expect(screen.getByText(/Quem pediu escolheu: deixar fora por enquanto/)).not.toBeNull()
    fireEvent.click(approve[approve.length - 1])
    await waitFor(() => expect(api.approveChannelAccountPublishStock).toHaveBeenCalledWith('acc-1', { previewId: 'pv-1', zeroDecision: 'Hold', version: 7 }))
  })

  it('prévia velha mostra a mensagem do servidor', async () => {
    const turnOn = await open()
    fireEvent.click(screen.getByLabelText('Não'))
    fireEvent.click(screen.getByLabelText('Zerar estes 2 anúncios'))
    vi.mocked(api.setChannelAccountPublishStock).mockRejectedValue(new ApiError(409, { code: 'preview_stale', detail: 'O estoque mudou desde a prévia. Confira de novo.' } as never))
    fireEvent.click(turnOn)
    expect(await screen.findByText('O estoque mudou desde a prévia. Confira de novo.')).not.toBeNull()
  })
})

describe('reserva de segurança (CA 17 e 20)', () => {
  it('chave desligada: salva direto e oferece "Conferir o estoque publicado"', async () => {
    vi.mocked(api.updateChannelAccountStockParameters).mockResolvedValue(detail({ safetyStockUnits: 2 }) as never)
    await renderPage(() => <StockParameters account={detail()} editable />)
    fireEvent.change(screen.getByLabelText(STOCK.safety), { target: { value: '2' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar reserva' }))
    await waitFor(() => expect(api.updateChannelAccountStockParameters).toHaveBeenCalledWith('acc-1', { stockLocationId: 'loc-1', safetyStockUnits: 2, previewId: null, version: 7, zeroDecision: null }))
    expect(await screen.findByRole('link', { name: STOCK.nextAfterSafety })).not.toBeNull()
  })

  it('chave ligada: mostra "Isto muda o estoque publicado de N anúncios" e grava com "Aplicar e reenviar"', async () => {
    vi.mocked(api.useGetChannelStockPreview).mockReturnValue(query(preview({ changed: 4 })))
    vi.mocked(api.updateChannelAccountStockParameters).mockResolvedValue(detail({ publishStockEnabled: true, safetyStockUnits: 2 }) as never)
    await renderPage(() => <StockParameters account={detail({ publishStockEnabled: true })} editable />)
    fireEvent.change(screen.getByLabelText(STOCK.safety), { target: { value: '2' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ver o que muda' }))
    expect(await screen.findByText(/Isto muda o estoque publicado de/)).not.toBeNull()
    // Com anúncios indo a zero, "Aplicar e reenviar" pede a mesma escolha de ligar (revisão, achado 2).
    expect((screen.getByRole('button', { name: STOCK.apply }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByLabelText('Deixar estes 2 fora por enquanto'))
    fireEvent.click(screen.getByRole('button', { name: STOCK.apply }))
    await waitFor(() => expect(api.updateChannelAccountStockParameters).toHaveBeenCalledWith('acc-1', expect.objectContaining({ previewId: 'pv-1', safetyStockUnits: 2, zeroDecision: 'Hold' })))
  })
})

describe('bloco "O que o canal enxerga" (CA 20)', () => {
  it('mostra a conta feita, o chip e a legenda com a chave desligada', async () => {
    vi.mocked(api.useGetChannelListingPublishedStock).mockReturnValue(query([line()]))
    await renderPage(() => <PublishedStockBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText('Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal')).not.toBeNull()
    expect(screen.getByText(STOCK.wouldPublish)).not.toBeNull()
  })

  it('kit mostra o componente que limita', async () => {
    vi.mocked(api.useGetChannelListingPublishedStock).mockReturnValue(query([line({ isKit: true, onHand: null, reserved: null, available: 7, safety: 0, target: 7, limitingCode: 'PAR-01', limitingName: 'Parafuso', limitingAvailable: 14 })]))
    await renderPage(() => <PublishedStockBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText('Limitado por: PAR-01 Parafuso, 14 disponíveis')).not.toBeNull()
  })

  it('sem permissão de ver o estoque, só o alvo', () => {
    expect(stockFormula(line({ onHand: null, reserved: null, available: null }))).toBe('8 no canal')
    expect(stockColumn(line({ available: null }))).toBe('8 no canal')
    expect(safetyError('')).not.toBeNull()
  })

  it('vazio oferece "Vincular"; erro oferece "Tentar de novo"', async () => {
    vi.mocked(api.useGetChannelListingPublishedStock).mockReturnValue(query([line({ state: 'Unlinked', linkId: null, target: null })]))
    const first = await renderPage(() => <PublishedStockBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText(STOCK.empty)).not.toBeNull()
    expect(screen.getByRole('link', { name: STOCK.emptyAction })).not.toBeNull()
    first.unmount()
    vi.mocked(api.useGetChannelListingPublishedStock).mockReturnValue(query(undefined, { isError: true }))
    await renderPage(() => <PublishedStockBlock accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText(STOCK.error)).not.toBeNull()
    expect(screen.getByRole('button', { name: STOCK.retry })).not.toBeNull()
  })
})
