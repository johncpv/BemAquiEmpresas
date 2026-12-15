import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountDetail, ChannelOrderListItem } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ImportOrdersSwitch } from './ChannelAccountPage'
import { ChannelOrdersPage } from './ChannelOrdersPage'
import { CANCEL_SALES_ORDER, channelBadge, EMPTY_ACTION, EMPTY_ORDERS, importLook, NEXT_STEP, openInChannel, ORDERS_ERROR, TURN_ON_EFFECT } from './orders'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useListChannelOrders: vi.fn(),
  useGetChannelOrderStages: () => ({ isPending: false, isError: false, data: { toPick: 0, toInvoice: 0, awaitingChannel: 0, toLabel: 0, blocked: 0, max: 50 }, refetch: () => undefined }),
  fetchChannelOrder: vi.fn(),
  retryChannelOrder: vi.fn(),
  setChannelAccountImportOrders: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
  notifyError: vi.fn(),
}))
vi.mock('@/hooks/useMediaQuery', async (original) => ({
  ...(await original<typeof import('@/hooks/useMediaQuery')>()),
  useMediaQuery: vi.fn(() => false),
}))

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, hidden: false, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

const account = { id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', status: 'Connected', channelReleased: true, connectedAt: '2026-12-01T12:00:00Z' }
const order = (over: Partial<ChannelOrderListItem> = {}): ChannelOrderListItem => ({
  id: 'o-1', accountId: 'acc-1', accountName: 'Loja Teste', channel: 'test', channelName: 'Canal Teste', externalId: '2000001', status: 'Paid', paidInChannel: true, total: 150,
  orderedAt: '2026-12-08T12:00:00Z', importState: 'Imported', reasons: [], salesOrderId: 'so-1', buyer: 'CO***', pendingKinds: [], salesOrderPaid: true, canRetry: false,
  fulfillment: 'Seller', shipBy: null, cartSize: 1, buyerCity: null, buyerState: null, hasGenericLine: false, critical: false, ...over,
})
const page = (items: ChannelOrderListItem[]) => ({ items, page: 1, pageSize: 20, total: items.length })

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

beforeEach(() => vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account])))
afterEach(() => vi.clearAllMocks())

describe('situação da importação (CA 20)', () => {
  it('cada situação tem texto e ícone; "Só no espelho" leva o motivo', () => {
    expect(importLook('Imported', []).label).toBe('Importado')
    expect(importLook('MirrorOnly', ['Anúncio sem vínculo']).label).toBe('Só no espelho: Anúncio sem vínculo')
    expect(importLook('BeforeImport', []).label).toBe('Anterior à importação')
    expect(importLook('Failed', []).label).toBe('Não foi possível importar')
  })
})

describe('Pedidos do canal (CA 14 e 20)', () => {
  it('mostra o pedido com "Pago no canal", a situação e "Tentar de novo" só no que não virou pedido', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([order(), order({ id: 'o-2', externalId: '2000002', importState: 'MirrorOnly', reasons: ['Anúncio sem vínculo'], salesOrderId: null, canRetry: true })])))
    vi.mocked(api.retryChannelOrder).mockResolvedValue(undefined as never)
    await renderPage(() => <ChannelOrdersPage />)
    expect(screen.getByText('2000001')).not.toBeNull()
    expect(screen.getAllByText('Pago no canal').length).toBe(2)
    expect(within(screen.getByRole('table')).getByText('Importado')).not.toBeNull()
    expect(within(screen.getByRole('table')).getByText('Só no espelho: Anúncio sem vínculo')).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Abrir o pedido' })).not.toBeNull()
    const retry = screen.getAllByRole('button', { name: 'Tentar de novo' })
    expect(retry.length).toBe(1)
    fireEvent.click(retry[0])
    await waitFor(() => expect(api.retryChannelOrder).toHaveBeenCalledWith('o-2'))
  })

  it('"Buscar pedido" chama a rota da conta com o número', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([order()])))
    vi.mocked(api.fetchChannelOrder).mockResolvedValue(undefined as never)
    await renderPage(() => <ChannelOrdersPage />)
    fireEvent.change(screen.getByLabelText('Número do pedido no canal'), { target: { value: ' 2000009 ' } })
    fireEvent.click(screen.getByRole('button', { name: 'Buscar pedido' }))
    await waitFor(() => expect(api.fetchChannelOrder).toHaveBeenCalledWith('acc-1', { number: '2000009' }))
  })

  it('importado e cancelado no canal leva a "Cancelar o pedido de venda"; pago no canal e não marcado pago pode tentar de novo', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([
      order({ status: 'Cancelled', paidInChannel: false, salesOrderPaid: false, pendingKinds: ['CancelledInChannel'] }),
      order({ id: 'o-3', externalId: '2000003', salesOrderPaid: false, canRetry: true }),
    ])))
    await renderPage(() => <ChannelOrdersPage />)
    expect(within(screen.getByRole('table')).getByText('Importado, cancelado no canal')).not.toBeNull()
    expect(screen.getByRole('link', { name: CANCEL_SALES_ORDER })).not.toBeNull()
    expect(screen.getAllByRole('button', { name: 'Tentar de novo' }).length).toBe(1)
  })

  it('sem permissão de editar, não mostra "Buscar pedido" nem "Tentar de novo"', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([order({ importState: 'Failed', salesOrderId: null, canRetry: true })])))
    await renderPage(() => <ChannelOrdersPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Buscar pedido' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Tentar de novo' })).toBeNull()
  })

  it('vazio, carregando e erro', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([])))
    const empty = await renderPage(() => <ChannelOrdersPage />)
    expect(screen.getByText(EMPTY_ORDERS)).not.toBeNull()
    expect(screen.getByRole('link', { name: EMPTY_ACTION })).not.toBeNull()
    empty.unmount()

    vi.mocked(api.useListChannelOrders).mockReturnValue(query(undefined, { isPending: true }))
    const loading = await renderPage(() => <ChannelOrdersPage />)
    expect(loading.container.querySelector('[aria-busy="true"]')).not.toBeNull()
    loading.unmount()

    const refetch = vi.fn()
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(undefined, { isError: true, refetch }))
    await renderPage(() => <ChannelOrdersPage />)
    expect(screen.getByText(ORDERS_ERROR)).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('a 400 px as linhas viram cartões com a situação no topo', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([order()])))
    await renderPage(() => <ChannelOrdersPage />)
    expect(screen.queryByRole('table')).toBeNull()
    const card = within(screen.getByRole('list', { name: 'Pedidos do canal' })).getAllByRole('listitem')[0]
    expect(card.firstElementChild?.textContent).toContain('Importado')
  })
})

describe('chave "Importar pedidos" (CA 2 e 20)', () => {
  const detail = (over: Partial<ChannelAccountDetail> = {}): ChannelAccountDetail => ({
    id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', nickname: 'Loja Teste', label: null, status: 'Connected', statusReason: null,
    channelReleased: true, connectedAt: '2026-12-01T12:00:00Z', pausedAt: null, importOrdersEnabled: false, publishStockEnabled: false, publishPriceEnabled: false,
    storeId: null, storeName: null, stockLocationId: null, stockLocationName: null, emailSoldWithoutStock: true, emailShippingDeadline: true, version: 7, ...over,
  })

  it('nasce desligada; ligar chama a rota com a versão', async () => {
    vi.mocked(api.setChannelAccountImportOrders).mockResolvedValue(detail({ importOrdersEnabled: true, version: 8 }) as never)
    await renderPage(() => <dl><ImportOrdersSwitch account={detail()} editable /></dl>)
    const toggle = screen.getByRole('switch', { name: 'Importar pedidos' })
    expect(toggle.getAttribute('aria-checked')).toBe('false')
    expect(screen.queryByRole('link', { name: NEXT_STEP })).toBeNull()
    fireEvent.click(toggle)
    await waitFor(() => expect(api.setChannelAccountImportOrders).toHaveBeenCalledWith('acc-1', { enabled: true, version: 7 }))
  })

  it('ligada, oferece "Ver os pedidos do canal" com a frase do efeito', async () => {
    await renderPage(() => <dl><ImportOrdersSwitch account={detail({ importOrdersEnabled: true })} editable /></dl>)
    expect(screen.getByRole('link', { name: NEXT_STEP })).not.toBeNull()
    expect(screen.getByText(TURN_ON_EFFECT)).not.toBeNull()
  })

  it('sem permissão de editar, só leitura', async () => {
    await renderPage(() => <dl><ImportOrdersSwitch account={detail()} editable={false} /></dl>)
    expect(screen.queryByRole('switch')).toBeNull()
    expect(screen.getByText('Desligado')).not.toBeNull()
  })
})

describe('número do canal (MKT-01e CA 23)', () => {
  it('mostra o selo com a sigla e o número do pacote, sem a chave interna; sem sigla, só o número', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(false)
    const cart = order({ id: 'o-3', channel: 'mercadolivre', channelName: 'Mercado Livre', externalId: 'pack-2000009', channelShortName: 'ML', channelNumber: '2000009', cartSize: 3 })
    vi.mocked(api.useListChannelOrders).mockReturnValue(query(page([cart, order()])))
    await renderPage(() => <ChannelOrdersPage />)
    const table = within(screen.getByRole('table'))
    expect(table.getByText('ML 2000009')).not.toBeNull()
    expect(table.queryByText('pack-2000009')).toBeNull()
    expect(table.getByText('2000001')).not.toBeNull()
    expect(table.getByText('Carrinho com 3 pedidos')).not.toBeNull()
  })

  it('o selo e a saída para o painel usam o nome do canal', () => {
    expect(channelBadge({ externalId: '1', channelName: 'Canal Teste' })).toBeNull()
    expect(openInChannel('Mercado Livre')).toBe('Abrir no Mercado Livre')
  })
})
