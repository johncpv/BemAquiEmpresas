import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { HeldStockDto, HeldStockPageDto, PublishedStockLineDto, StockBreakerDto, StockSendSummaryDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelHeldPage } from './ChannelHeldPage'
import { StockSendCard } from './StockSendCard'
import { PublishedStockBlock, StockHistory } from './PublishedStock'
import { StockBreaker } from './StockBreaker'
import { fixedPhrase, historyLine, latencyPhrase, parseFactor, SEND, shortReason, signedDifference, stockLook } from './stock'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelHeldStock: vi.fn(),
  useGetChannelStockSendSummary: vi.fn(),
  useGetChannelStockBreaker: vi.fn(),
  useGetChannelListingStockHistory: vi.fn(),
  useGetChannelListingPublishedStock: vi.fn(),
  useChannelAccountOptions: vi.fn(() => ({ data: { stores: [], stockLocations: [] } })),
  approveChannelHeldStock: vi.fn(),
  discardChannelHeldStock: vi.fn(),
  resendChannelLinkStock: vi.fn(),
  setChannelStockBreaker: vi.fn(),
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

const held = (over: Partial<HeldStockDto> = {}): HeldStockDto => ({
  accountId: 'acc-1', accountName: 'Loja Teste', linkId: 'k-1', listingId: 'l-1', variationId: null, externalId: 'MLB1', title: 'Parafuso M6', variation: null,
  channelQuantity: 12, target: 412, difference: 400, cause: 'event', causeLabel: 'Movimento de estoque', heldAt: '2026-12-09T13:00:00Z', ...over,
})
const page = (items: HeldStockDto[], canApprove: boolean): HeldStockPageDto => ({ items, total: items.length, canApprove, latestHeldAt: items[0]?.heldAt ?? null })

async function renderPage(ui: () => ReactNode, actions: string[] = ['view', 'approve']) {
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

describe('textos do envio de estoque (CA 13, 18 e 21)', () => {
  it('chips, correção, histórico, diferença, tempo e proporção', () => {
    expect(stockLook('Held').label).toBe('Retido: aguarda aprovação')
    expect(stockLook('Failed', 'O canal não respondeu depois de várias tentativas.').label).toBe('Erro: O canal não respondeu depois de várias tentativas')
    expect(stockLook('Rejected').label).toBe('Erro no envio')
    expect(stockLook('InSync').label).toBe('Em dia')
    expect(shortReason('a'.repeat(80))).toHaveLength(60)
    expect(fixedPhrase('2026-12-09T15:00:00Z', 12, 8)).toBe('Corrigido pela conferência em 09/12/2026: o canal tinha 12, foi para 8')
    expect(fixedPhrase(null, 12, 8)).toBeNull()
    expect(historyLine('Sent', 'Movimento de estoque', 10, 7)).toBe('Enviado · movimento de estoque · 10 → 7')
    expect(signedDifference(400)).toBe('+400')
    expect(signedDifference(-4)).toBe('−4')
    expect(latencyPhrase(20)).toBe('Estoque chega ao canal em cerca de 20 s')
    expect(parseFactor('1,5')).toBe(1.5)
    expect(parseFactor('1')).toContain('não pode ser desligado')
    expect(parseFactor('2,555')).toContain('duas casas')
  })
})

describe('Retidos (CA 17 e 21)', () => {
  it('carregando, erro e vazio', async () => {
    vi.mocked(api.useListChannelHeldStock).mockReturnValue(query(undefined, { isPending: true }))
    const { unmount } = await renderPage(() => <ChannelHeldPage />)
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull()
    unmount()

    const refetch = vi.fn()
    vi.mocked(api.useListChannelHeldStock).mockReturnValue(query(undefined, { isError: true, refetch }))
    const second = await renderPage(() => <ChannelHeldPage />)
    expect(await screen.findByText(SEND.heldError)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
    second.unmount()

    vi.mocked(api.useListChannelHeldStock).mockReturnValue(query(page([], true)))
    await renderPage(() => <ChannelHeldPage />)
    expect(await screen.findByText(SEND.heldEmpty)).toBeTruthy()
  })

  it('quem aprova vê No canal, Seria publicado e a diferença, aprova e recebe o próximo passo', async () => {
    vi.mocked(api.useListChannelHeldStock).mockReturnValue(query(page([held(), held({ linkId: 'k-2', listingId: 'l-2', title: 'Porca M6', target: 30, difference: 18 })], true)))
    vi.mocked(api.approveChannelHeldStock).mockResolvedValue({ count: 1 } as never)
    await renderPage(() => <ChannelHeldPage />)
    expect(await screen.findByText('412')).toBeTruthy()
    expect(screen.getByText('(+400)')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Aprovar todos (2)' })).toBeTruthy()
    const row = screen.getByText('Parafuso M6').closest('li') as HTMLElement
    const approve = within(row).getByRole('button', { name: 'Aprovar' })
    expect(approve.className).toContain('min-h-11')
    fireEvent.click(approve)
    await waitFor(() => expect(api.approveChannelHeldStock).toHaveBeenCalledWith('acc-1', { items: [{ linkId: 'k-1', target: 412 }], all: false }))
    expect(await screen.findByRole('link', { name: SEND.nextAfterApprove })).toBeTruthy()
  })

  it('sem a ação de aprovar, lê e vê "Aguarda aprovação de quem administra"', async () => {
    vi.mocked(api.useListChannelHeldStock).mockReturnValue(query(page([held()], false)))
    await renderPage(() => <ChannelHeldPage />, ['view'])
    expect((await screen.findAllByText(/Aguarda aprovação de quem administra/)).length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: 'Aprovar' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Descartar' })).toBeNull()
  })

  it('cartão da visão geral: "Retidos (N)" com "Conferir" ou a espera', async () => {
    const summary = (canApprove: boolean): StockSendSummaryDto => ({
      held: 3, canApprove, targetSeconds: 60,
      accounts: [{ accountId: 'acc-1', name: 'Loja Teste', held: 3, latencySeconds: 20, late: false }, { accountId: 'acc-2', name: 'Loja Dois', held: 0, latencySeconds: 90, late: true }],
    })
    vi.mocked(api.useGetChannelStockSendSummary).mockReturnValue(query(summary(true)))
    const { unmount } = await renderPage(() => <StockSendCard />)
    expect(await screen.findByRole('link', { name: SEND.check })).toBeTruthy()
    expect(screen.getByText('Estoque chega ao canal em cerca de 20 s')).toBeTruthy()
    expect(screen.getByText(SEND.late)).toBeTruthy()
    unmount()

    vi.mocked(api.useGetChannelStockSendSummary).mockReturnValue(query(summary(false)))
    await renderPage(() => <StockSendCard />, ['view'])
    expect(await screen.findByText(SEND.heldWaiting)).toBeTruthy()
    expect(screen.queryByRole('link', { name: SEND.check })).toBeNull()
  })
})

describe('detalhe do anúncio e limites (CA 18, 19 e 21)', () => {
  const line = (over: Partial<PublishedStockLineDto> = {}): PublishedStockLineDto => ({
    listingId: 'l-1', variationId: null, variation: null, linkId: 'k-1', linkVersion: 1, productId: 'p-1', productCode: 'PAR-01', productName: 'Parafuso', isKit: false,
    onHand: 10, reserved: 2, available: 8, safety: 0, unitsPerSale: 1, target: 8, channelQuantity: 8, channelQuantityRead: true, state: 'InSync', reason: null,
    limitingCode: null, limitingName: null, limitingAvailable: null, publishStock: true, exercised: true, published: 8, publishedAt: '2026-12-09T15:00:00Z',
    fixedAt: '2026-12-09T15:00:00Z', fixedFrom: 12, fixedTo: 8, heldCause: null, ...over,
  })

  it('mostra a correção da conferência e "Reenviar estoque" no erro', async () => {
    vi.mocked(api.useGetChannelListingPublishedStock).mockReturnValue(query([line({ state: 'Failed', reason: 'O canal não respondeu depois de várias tentativas.' })]))
    vi.mocked(api.resendChannelLinkStock).mockResolvedValue(undefined as never)
    await renderPage(() => <PublishedStockBlock accountId="acc-1" listingId="l-1" />, ['view', 'edit'])
    expect(await screen.findByText('Corrigido pela conferência em 09/12/2026: o canal tinha 12, foi para 8')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: SEND.resend }))
    await waitFor(() => expect(api.resendChannelLinkStock).toHaveBeenCalledWith('acc-1', 'k-1'))
  })

  it('histórico: carregando, vazio e linhas', async () => {
    vi.mocked(api.useGetChannelListingStockHistory).mockReturnValue(query([]))
    const { unmount } = await renderPage(() => <StockHistory accountId="acc-1" listingId="l-1" />)
    expect(await screen.findByText(SEND.historyEmpty)).toBeTruthy()
    unmount()
    vi.mocked(api.useGetChannelListingStockHistory).mockReturnValue(query([
      { linkId: 'k-1', at: '2026-12-09T15:00:00Z', outcome: 'Fixed', cause: 'sweep', causeLabel: 'Conferência', from: 12, to: 8 },
    ]))
    await renderPage(() => <StockHistory accountId="acc-1" listingId="l-1" />)
    expect(await screen.findByText('Corrigido pela conferência · conferência · 12 → 8')).toBeTruthy()
  })

  it('limites: só quem aprova muda; fora da faixa não salva', async () => {
    const data: StockBreakerDto = { stockRiseLimitUnits: 50, stockRiseLimitFactor: 2, publishBatchLimit: 50, riseUnitsCeiling: 1000, riseFactorCeiling: 10, batchLimitCeiling: 500, version: 3 }
    vi.mocked(api.useGetChannelStockBreaker).mockReturnValue(query(data))
    vi.mocked(api.setChannelStockBreaker).mockResolvedValue({ ...data, stockRiseLimitUnits: 20, version: 4 } as never)
    const { unmount } = await renderPage(() => <StockBreaker accountId="acc-1" />, ['view'])
    expect((await screen.findByLabelText(SEND.riseUnits) as HTMLInputElement).disabled).toBe(true)
    expect(screen.queryByRole('button', { name: SEND.saveBreaker })).toBeNull()
    unmount()

    await renderPage(() => <StockBreaker accountId="acc-1" />, ['view', 'approve'])
    const units = await screen.findByLabelText(SEND.riseUnits)
    fireEvent.change(units, { target: { value: '0' } })
    expect((screen.getByRole('button', { name: SEND.saveBreaker }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(units, { target: { value: '20' } })
    fireEvent.click(screen.getByRole('button', { name: SEND.saveBreaker }))
    await waitFor(() => expect(api.setChannelStockBreaker).toHaveBeenCalledWith('acc-1', { stockRiseLimitUnits: 20, stockRiseLimitFactor: 2, publishBatchLimit: 50, version: 3 }))
  })
})
