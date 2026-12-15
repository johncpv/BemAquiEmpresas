import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelOrderListItem, ChannelPendingItem } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { AwaitingLinkOrders } from './AwaitingLinkOrders'
import { ChannelPendingsPage } from './ChannelPendingsPage'
import { actionLabel, EMPTY_PENDINGS, EMPTY_PENDINGS_ACTION, GENERIC_CONFIRM, moreText, PENDINGS_ERROR, RESOLVED, shipByText } from './pendings'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelPendings: vi.fn(),
  useListChannelOrders: vi.fn(),
  useGetChannelOrderSettings: vi.fn(),
  markChannelPendingSeen: vi.fn(),
  markChannelPendingDone: vi.fn(),
  applyGenericProductToChannelOrder: vi.fn(),
  retryChannelOrder: vi.fn(),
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

const pending = (over: Partial<ChannelPendingItem> = {}): ChannelPendingItem => ({
  id: 'p-1', channelOrderId: 'o-1', accountId: 'acc-1', accountName: 'Loja Teste', channel: 'test', channelName: 'Canal Teste', externalId: '2000001', total: 150,
  openedAt: '2026-12-08T12:00:00Z', shipBy: '2026-12-05T17:00:00Z', kind: 'SoldWithoutStock', title: 'Vendido sem saldo', effect: 'Falta saldo para separar o pedido.',
  detail: null, amount: null, awaitingChannel: false, doneAt: null, critical: true, salesOrderId: 'so-1', panelUrl: 'https://vendas.canal-teste.invalid/pedidos/2000001',
  stockLocationId: 'loc-1', shortages: [{ itemId: 'i-1', description: 'Mesa de jantar', requested: 3, reserved: 1, missing: 2 }],
  actions: ['adjust_stock', 'buy', 'reserve_other', 'cancel_in_channel', 'done', 'view_order'], ...over,
})
const page = (items: ChannelPendingItem[], more = 0) => ({ items, page: 1, pageSize: 20, total: items.length, more })

async function renderPage(ui: () => ReactNode, nav: NavigationValue = navigationOf(['view', 'edit'])) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider>
        <NavigationContext.Provider value={nav}><div data-testid="tela">{ui()}</div></NavigationContext.Provider>
      </ThemeProvider>
    </QueryClientProvider>
  ))
  await screen.findByTestId('tela')
  return rendered
}

afterEach(() => vi.clearAllMocks())

describe('textos das pendências', () => {
  it('prazo no horário de Brasília e a saída do canal com o nome dele', () => {
    expect(shipByText('2026-12-05T17:00:00Z')).toBe('Despachar até 05/12 às 14h')
    expect(shipByText('2026-12-05T17:30:00Z')).toBe('Despachar até 05/12 às 14h30')
    expect(actionLabel('cancel_in_channel', 'Canal Teste')).toBe('Cancelar no Canal Teste (abre em outra aba)')
    expect(actionLabel('done', 'Canal Teste')).toBe('Já fiz')
    expect(actionLabel('send_invoice_in_channel', 'Canal Teste')).toBe('Enviar a nota no Canal Teste (abre em outra aba)')
    expect(actionLabel('mark_seen', 'Canal Teste')).toBe('Marcar como visto')
    expect(actionLabel('new_sales_order', 'Canal Teste')).toBe('Lançar pedido de venda')
    expect(moreText(3)).toBe('e mais 3 pendências: filtre por conta, canal ou tipo')
    expect(GENERIC_CONFIRM).toContain('nota fiscal')
  })
})

describe('Pendências (CA 11 a 13 e 20)', () => {
  it('vendido sem saldo mostra as faltas, o prazo e as saídas; "Já fiz" anuncia a pendência resolvida', async () => {
    vi.mocked(api.useListChannelPendings).mockReturnValue(query(page([pending()])))
    vi.mocked(api.markChannelPendingDone).mockResolvedValue(pending({ awaitingChannel: true }) as never)
    await renderPage(() => <ChannelPendingsPage />)
    expect(screen.getByText('Despachar até 05/12 às 14h')).not.toBeNull()
    expect(screen.getByText(/Mesa de jantar: faltam/)).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Ajustar estoque' })).not.toBeNull()
    const channel = screen.getByRole('link', { name: 'Cancelar no Canal Teste (abre em outra aba)' })
    expect(channel.getAttribute('href')).toBe('https://vendas.canal-teste.invalid/pedidos/2000001')
    expect(channel.getAttribute('target')).toBe('_blank')
    expect(channel.getAttribute('rel')).toContain('noopener')
    fireEvent.click(screen.getByRole('button', { name: 'Já fiz' }))
    await waitFor(() => expect(api.markChannelPendingDone).toHaveBeenCalledWith('p-1'))
    await waitFor(() => expect(screen.getByRole('status', { hidden: true }).textContent).toBe(RESOLVED))
  })

  it('abaixo do mínimo tem "Marcar como visto"; quem só vê não tem as saídas que mudam algo', async () => {
    const below = pending({ id: 'p-2', kind: 'SoldBelowMinimum', title: 'Vendido abaixo do mínimo', critical: false, shortages: [], amount: 40, actions: ['mark_seen', 'price_table', 'view_order'] })
    vi.mocked(api.useListChannelPendings).mockReturnValue(query(page([below])))
    vi.mocked(api.markChannelPendingSeen).mockResolvedValue(below as never)
    const view = await renderPage(() => <ChannelPendingsPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Marcar como visto' }))
    await waitFor(() => expect(api.markChannelPendingSeen).toHaveBeenCalledWith('p-2'))
    view.unmount()

    await renderPage(() => <ChannelPendingsPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Marcar como visto' })).toBeNull()
    expect(screen.getByRole('link', { name: 'Ver tabela de preço' })).not.toBeNull()
  })

  it('estados de vazio e de erro com os textos da história', async () => {
    vi.mocked(api.useListChannelPendings).mockReturnValue(query(page([])))
    const empty = await renderPage(() => <ChannelPendingsPage />)
    expect(screen.getByText(EMPTY_PENDINGS)).not.toBeNull()
    expect(screen.getByRole('link', { name: EMPTY_PENDINGS_ACTION })).not.toBeNull()
    empty.unmount()

    vi.mocked(api.useListChannelPendings).mockReturnValue(query(undefined, { isError: true }))
    await renderPage(() => <ChannelPendingsPage />)
    expect(screen.getByText(PENDINGS_ERROR)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Tentar de novo' })).not.toBeNull()
  })

  it('a 400 px as pendências viram cartões com o prazo no topo', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useListChannelPendings).mockReturnValue(query(page([pending()])))
    await renderPage(() => <ChannelPendingsPage />)
    const card = within(screen.getByRole('list', { name: 'Pendências' })).getAllByRole('listitem')[0]
    expect(card.firstElementChild?.textContent).toBe('Despachar até 05/12 às 14h')
    vi.mocked(useMediaQuery).mockReturnValue(false)
  })
})

describe('Aguardando vínculo na lista de pedidos (CA 7 e 9)', () => {
  const awaiting: ChannelOrderListItem = {
    id: 'o-9', accountId: 'acc-1', accountName: 'Loja Teste', channel: 'test', channelName: 'Canal Teste', externalId: '2000009', status: 'Paid', paidInChannel: true, total: 80,
    orderedAt: '2026-12-08T12:00:00Z', importState: 'MirrorOnly', reasons: ['anúncio sem vínculo'], salesOrderId: null, buyer: 'CO***', pendingKinds: ['AwaitingLink'],
    salesOrderPaid: false, canRetry: true, fulfillment: 'Seller', shipBy: '2026-12-05T17:00:00Z', cartSize: 1, buyerCity: 'São Paulo', buyerState: 'SP', hasGenericLine: false, critical: true,
  }

  it('mostra o prazo e "Vincular agora"; "Usar produto genérico" só com o parâmetro ligado e confirmação', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query({ items: [awaiting], page: 1, pageSize: 50, total: 1 }))
    vi.mocked(api.useGetChannelOrderSettings).mockReturnValue(query({ genericProductEnabled: false, genericProductId: null, genericProductName: null, deadlineWarningHours: 24, version: 1 }))
    const off = await renderPage(() => <AwaitingLinkOrders />)
    expect(screen.getByText('Despachar até 05/12 às 14h')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Vincular agora' })).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Usar produto genérico' })).toBeNull()
    off.unmount()

    vi.mocked(api.useGetChannelOrderSettings).mockReturnValue(query({ genericProductEnabled: true, genericProductId: 'g-1', genericProductName: 'Genérico', deadlineWarningHours: 24, version: 2 }))
    vi.mocked(api.applyGenericProductToChannelOrder).mockResolvedValue({ channelOrderId: 'o-9', queued: true, stillUnlinked: 0 } as never)
    await renderPage(() => <AwaitingLinkOrders />)
    fireEvent.click(screen.getByRole('button', { name: 'Usar produto genérico' }))
    expect(await screen.findByText(GENERIC_CONFIRM)).not.toBeNull()
    const dialog = screen.getByRole('alertdialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Usar produto genérico' }))
    await waitFor(() => expect(api.applyGenericProductToChannelOrder).toHaveBeenCalledWith('o-9'))
  })

  it('sem a permissão de ver os canais, nada aparece', async () => {
    vi.mocked(api.useListChannelOrders).mockReturnValue(query({ items: [awaiting], page: 1, pageSize: 50, total: 1 }))
    vi.mocked(api.useGetChannelOrderSettings).mockReturnValue(query(undefined))
    await renderPage(() => <AwaitingLinkOrders />, navigationOf([]))
    expect(screen.queryByText('Aguardando vínculo')).toBeNull()
  })
})
