import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelNoticeItem, ChannelNoticesPageDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelAccountNotices } from './ChannelAccountNotices'
import { NOTICES_EMPTY, NOTICES_ERROR, noticeLook, noticeSubject, REPROCESS } from './notices'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccountNotices: vi.fn(),
  reprocessChannelAccountNotice: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))

const notice = (over: Partial<ChannelNoticeItem> = {}): ChannelNoticeItem => ({
  id: 'n-1', subject: 'order', resourceId: '123', receivedAt: '2026-12-06T17:00:00Z', status: 'Processed', reason: null, stalled: false, ...over,
})
const page = (items: ChannelNoticeItem[]): ChannelNoticesPageDto => ({ items, page: 1, pageSize: 20, total: items.length })

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

async function renderTab(actions = ['view', 'edit']) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={navigationOf(actions)}><ChannelAccountNotices accountId="acc-1" /></NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

afterEach(() => vi.clearAllMocks())

describe('textos da aba Avisos (MKT-00c2 CA 20)', () => {
  it('o assunto e a situação ficam em português, sem termo técnico', () => {
    expect(noticeSubject('order')).toBe('Pedido')
    expect(noticeSubject('listing')).toBe('Anúncio')
    expect(noticeSubject('shipment')).toBe('Envio')
    expect(noticeSubject('desconhecido')).toBe('Outro')
    expect(noticeLook('Ignored').label).toBe('Ignorado')
    expect(noticeLook('DeadLettered')).toMatchObject({ tone: 'crit', label: 'Parado' })
  })
})

describe('aba Avisos da conta (MKT-00c2 CA 21)', () => {
  it('carregando mostra as linhas-esqueleto', async () => {
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(undefined, { isPending: true }))
    await renderTab()
    expect(screen.getByLabelText('Carregando os avisos')).toHaveAttribute('aria-busy', 'true')
  })

  it('vazio explica quando os avisos chegam', async () => {
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(page([])))
    await renderTab()
    expect(screen.getByText(NOTICES_EMPTY)).toBeInTheDocument()
  })

  it('erro diz o que houve e tenta de novo', async () => {
    const refetch = vi.fn()
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(undefined, { isError: true, refetch }))
    await renderTab()
    expect(screen.getByText(NOTICES_ERROR)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('lista assunto, número, situação e o motivo do ignorado, sem "Processar de novo" fora do parado', async () => {
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(page([
      notice(),
      notice({ id: 'n-2', status: 'Ignored', reason: 'Conta pausada: a varredura confere depois de retomar' }),
    ])))
    await renderTab()
    expect(screen.getAllByText('Pedido').length).toBeGreaterThan(0)
    expect(screen.getAllByText('123').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Ignorado').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Conta pausada: a varredura confere depois de retomar').length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: REPROCESS })).toBeNull()
  })

  it('aviso parado oferece "Processar de novo" a quem edita e chama a API', async () => {
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(page([notice({ status: 'DeadLettered', stalled: true, reason: 'Falha' })])))
    vi.mocked(api.reprocessChannelAccountNotice).mockResolvedValue(undefined as never)
    await renderTab()
    fireEvent.click(screen.getAllByRole('button', { name: REPROCESS })[0])
    await waitFor(() => expect(api.reprocessChannelAccountNotice).toHaveBeenCalledWith('acc-1', 'n-1'))
  })

  it('sem marketplaces.edit, o aviso parado não tem o botão', async () => {
    vi.mocked(api.useListChannelAccountNotices).mockReturnValue(query(page([notice({ status: 'DeadLettered', stalled: true })])))
    await renderTab(['view'])
    expect(screen.queryByRole('button', { name: REPROCESS })).toBeNull()
  })
})
