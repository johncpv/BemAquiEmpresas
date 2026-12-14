import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelIncidentRow } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelIncidentsPage } from './ChannelIncidentsPage'
import { ChannelOrderIncidents } from './ChannelOrderIncidents'
import { deadlineLook, EMPTY_INCIDENTS, emptyText, INCIDENTS_ERROR, incidentActionLabel, nextStepLabel, respondByText, situationLabel, TASK_DONE } from './incidents'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelIncidents: vi.fn(),
  useGetChannelOrderBySalesOrder: vi.fn(),
  useGetChannelOrderIncidents: vi.fn(),
  completeChannelIncidentTask: vi.fn(),
  completeChannelOrderTask: vi.fn(),
  confirmChannelOrderCancellation: vi.fn(),
  markChannelPendingDone: vi.fn(),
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

const row = (over: Partial<ChannelIncidentRow> = {}): ChannelIncidentRow => ({
  id: 'i-1', source: 'incident', channelOrderId: 'o-1', accountId: 'acc-1', accountName: 'Loja Teste', channel: 'test', channelName: 'Canal Teste', externalOrderId: '2000010',
  salesOrderId: 'so-1', kind: 'Claim', title: 'Reclamação', open: true, awaitingYou: true, awaitingChannel: false, deadline: '2026-12-08T21:00:00Z', deadlineState: 'late',
  deadlineText: null, amount: null, reasonCode: 'PDD_NOT_RECEIVED', outcome: null, openedAt: '2026-12-08T12:00:00Z', doneAt: null,
  panelUrl: 'https://vendas.canal-teste.invalid/pedidos/2000010', invoiceId: null, restricted: false, notice: null, actions: ['respond_in_channel', 'done', 'view_order'], ...over,
})
const invoiceTask = (over: Partial<ChannelIncidentRow> = {}) => row({
  id: 't-1', source: 'task', kind: 'CancelOrReturnInvoice', title: 'Cancelar ou devolver a nota', deadline: '2026-12-09T13:32:00Z', deadlineState: 'today',
  deadlineText: 'Dá para cancelar até 09/12 às 10h32. Depois disso, só com nota de devolução.', invoiceId: 'nf-1', panelUrl: null, reasonCode: null,
  actions: ['cancel_invoice', 'mark_resolved', 'view_order'], ...over,
})
const page = (items: ChannelIncidentRow[]) => ({ items, page: 1, pageSize: 20, total: items.length })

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

describe('textos das ocorrências', () => {
  it('saídas, prazo e próximo passo', () => {
    expect(incidentActionLabel('respond_in_channel', 'Canal Teste')).toBe('Responder no Canal Teste (abre em outra aba)')
    expect(incidentActionLabel('cancel_invoice', 'Canal Teste')).toBe('Cancelar a nota')
    expect(incidentActionLabel('return_invoice', 'Canal Teste')).toBe('Emitir nota de devolução')
    expect(incidentActionLabel('mark_received', 'Canal Teste')).toBe('Marcar como recebida')
    expect(deadlineLook('late')).toEqual({ tone: 'crit', label: 'Atrasada' })
    expect(deadlineLook('today')).toEqual({ tone: 'warn', label: 'Vence hoje' })
    expect(deadlineLook(null)).toBeNull()
    expect(respondByText('2026-12-08T21:00:00Z')).toBe('Responder até 08/12 às 18h')
    expect(nextStepLabel('view_payouts')).toBe('Ver repasses')
    expect(nextStepLabel('back_to_queue')).toBe('Voltar para a fila')
    expect(nextStepLabel('view_order')).toBe('Ver o pedido')
    expect(incidentActionLabel('confirm_cancel', 'Canal Teste')).toBe('Confirmar cancelamento')
    expect(emptyText(undefined)).toBe(EMPTY_INCIDENTS)
    expect(situationLabel({ open: true, awaitingYou: false, awaitingChannel: false, restricted: true })).toBe('Com quem cuida do fiscal')
  })
})

describe('ChannelIncidentsPage', () => {
  it('carregando, vazio e erro', async () => {
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(undefined, { isPending: true }))
    const { unmount } = await renderPage(() => <ChannelIncidentsPage />)
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull()
    unmount()

    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([])))
    const empty = await renderPage(() => <ChannelIncidentsPage />)
    expect(await screen.findByText(EMPTY_INCIDENTS)).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Ver pedidos do canal' })).not.toBeNull()
    empty.unmount()

    const refetch = vi.fn()
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(undefined, { isError: true, refetch }))
    await renderPage(() => <ChannelIncidentsPage />)
    expect(await screen.findByText(INCIDENTS_ERROR)).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })

  it('reclamação atrasada com texto, "Responder no canal" em outra aba e o prazo da nota com a saída para o Fiscal', async () => {
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([row(), invoiceTask()])))
    await renderPage(() => <ChannelIncidentsPage />)
    const table = await screen.findByRole('table')
    expect(within(table).getByText('Atrasada')).not.toBeNull()
    expect(within(table).getByText('Vence hoje')).not.toBeNull()
    const respond = within(table).getByRole('link', { name: 'Responder no Canal Teste (abre em outra aba)' })
    expect(respond.getAttribute('target')).toBe('_blank')
    expect(respond.getAttribute('rel')).toContain('noopener')
    expect(within(table).getByText(/Dá para cancelar até 09\/12 às 10h32/)).not.toBeNull()
    expect(within(table).getByRole('link', { name: 'Cancelar a nota' }).getAttribute('href')).toContain('/app/fiscal/saida/nf-1')
  })

  it('MKT-01i: motivo e andamento com o nome do canal em português e, sem o nome, o código', async () => {
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([
      row({ reasonCode: 'PNR1', reasonName: 'Produto não recebido' }),
      row({ id: 'i-2', kind: 'Return', title: 'Devolução', reasonCode: 'X9', reasonName: null, outcome: 'return_shipped', outcomeName: 'Mercadoria a caminho', actions: ['register_return'] }),
    ])))
    await renderPage(() => <ChannelIncidentsPage />)
    const table = await screen.findByRole('table')
    expect(within(table).getByText(/Motivo no canal: Produto não recebido/)).not.toBeNull()
    expect(within(table).getByText('X9')).not.toBeNull()
    expect(within(table).getByText(/Andamento: Mercadoria a caminho/)).not.toBeNull()
    expect(within(table).queryByText('PNR1')).toBeNull()
  })

  it('sem fiscal.approve, a tarefa da nota é só o aviso, sem ações', async () => {
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([invoiceTask({
      restricted: true, notice: 'Há uma nota a cancelar ou devolver: avise quem cuida do fiscal', deadline: null, deadlineState: null, deadlineText: null, invoiceId: null, actions: [],
    })])))
    await renderPage(() => <ChannelIncidentsPage />)
    expect(await screen.findByText('Há uma nota a cancelar ou devolver: avise quem cuida do fiscal')).not.toBeNull()
    expect(screen.queryByRole('link', { name: 'Cancelar a nota' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Marcar como resolvida' })).toBeNull()
  })

  it('"Marcar como resolvida" conclui e oferece "Ver repasses" quando há valor', async () => {
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([invoiceTask({ amount: 40 })])))
    vi.mocked(api.completeChannelOrderTask).mockResolvedValue({ row: invoiceTask(), nextStep: 'view_payouts' } as never)
    await renderPage(() => <ChannelIncidentsPage />)
    fireEvent.click(await screen.findByRole('button', { name: 'Marcar como resolvida' }))
    await waitFor(() => expect(api.completeChannelOrderTask).toHaveBeenCalledWith('t-1'))
    expect(await screen.findByRole('link', { name: 'Ver repasses' })).not.toBeNull()
    expect(screen.getAllByText(TASK_DONE).length).toBeGreaterThan(0)
  })

  it('"Confirmar cancelamento" pede a confirmação com o mesmo verbo, sem falar em ajuste de estoque, e oferece "Ver o pedido"', async () => {
    const confirmTask = invoiceTask({
      id: 't-2', kind: 'ConfirmCancellation', title: 'Confirmar cancelamento / receber a devolução', deadline: null, deadlineState: null, deadlineText: null, invoiceId: null,
      notice: 'Confirmado o cancelamento, a venda é estornada e a mercadoria volta ao estoque pelo estorno', actions: ['confirm_cancel', 'view_order'],
    })
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([confirmTask])))
    vi.mocked(api.confirmChannelOrderCancellation).mockResolvedValue({ row: { ...confirmTask, open: false, actions: ['view_order'] }, nextStep: 'view_order' } as never)
    await renderPage(() => <ChannelIncidentsPage />)
    fireEvent.click(await screen.findByRole('button', { name: 'Confirmar cancelamento' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).queryByText(/ajuste de estoque/i)).toBeNull()
    expect(api.confirmChannelOrderCancellation).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirmar cancelamento' }))
    await waitFor(() => expect(api.confirmChannelOrderCancellation).toHaveBeenCalledWith('t-2'))
    await waitFor(() => expect(screen.getAllByRole('link', { name: 'Ver o pedido' })).toHaveLength(2))
  })

  it('a 400 px vira cartão com o prazo no topo; só ver não mostra os botões de concluir', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useListChannelIncidents).mockReturnValue(query(page([row({ kind: 'Return', title: 'Devolução', actions: ['mark_received'], deadline: null, deadlineState: null })])))
    await renderPage(() => <ChannelIncidentsPage />, navigationOf(['view']))
    const list = await screen.findByRole('list', { name: 'Ocorrências' })
    expect(within(list).getByText('Devolução')).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Marcar como recebida' })).toBeNull()
    vi.mocked(useMediaQuery).mockReturnValue(false)
  })
})

describe('ChannelOrderIncidents (aba do pedido)', () => {
  it('mostra o que o sistema fez sozinho e as ocorrências', async () => {
    vi.mocked(api.useGetChannelOrderBySalesOrder).mockReturnValue(query({ id: 'o-1' }))
    vi.mocked(api.useGetChannelOrderIncidents).mockReturnValue(query({ channelOrderId: 'o-1', systemActions: ['Cancelado pelo comprador no canal. Reserva liberada.'], items: [row()] }))
    await renderPage(() => <ChannelOrderIncidents salesOrderId="so-1" />)
    expect(await screen.findByText('Cancelado pelo comprador no canal. Reserva liberada.')).not.toBeNull()
    expect(screen.getByText('Reclamação')).not.toBeNull()
  })
})
