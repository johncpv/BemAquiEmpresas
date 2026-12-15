import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAutoInvoiceView } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelAutoInvoice } from './ChannelAutoInvoice'
import { AUTO_INVOICE } from './invoices'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelAutoInvoice: vi.fn(),
  useGetChannelAutoInvoiceGeneral: vi.fn(),
  authorizeChannelAutoInvoice: vi.fn(),
  pauseChannelAutoInvoice: vi.fn(),
  revokeChannelAutoInvoice: vi.fn(),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
}))

afterEach(() => vi.clearAllMocks())

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider>{ui()}</ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

const view = (over: Partial<ChannelAutoInvoiceView> = {}): ChannelAutoInvoiceView => ({
  enabled: false, authorizedBy: null, authorizedAt: null, terms: 'Autorizo emitir sozinho as notas dos pedidos pagos deste canal.', termsHash: 'h1', acceptedTerms: null, dailyCount: 0, dailyAmount: 0, failureLimit: 3, failures: 0, pausedAt: null, pauseReason: null,
  endedAt: null, endReason: null, todayCount: 0, todayAmount: 0, generalPausedAt: null, accountStatus: 'Connected', version: 7, canAuthorize: true, canPause: true, ...over,
} as ChannelAutoInvoiceView)

const general = { pausedAt: null, pausedBy: null, canPause: true, canResume: true }

describe('Emitir a nota sem clique (MKT-00p2 CA 11)', () => {
  it('mostra carregando e o erro com "Tentar de novo"', async () => {
    vi.mocked(api.useGetChannelAutoInvoiceGeneral).mockReturnValue(query(general))
    vi.mocked(api.useGetChannelAutoInvoice).mockReturnValue(query(undefined, { isPending: true }))
    const { unmount } = await renderUi(() => <ChannelAutoInvoice accountId="acc-1" />)
    expect(screen.getByLabelText(AUTO_INVOICE.title).getAttribute('aria-busy')).toBe('true')
    unmount()
    vi.mocked(api.useGetChannelAutoInvoice).mockReturnValue(query(undefined, { isError: true }))
    await renderUi(() => <ChannelAutoInvoice accountId="acc-1" />)
    expect(await screen.findByText(AUTO_INVOICE.loadError)).toBeTruthy()
  })

  it('desligada: diz o que muda antes e só autoriza com o aceite marcado', async () => {
    vi.mocked(api.useGetChannelAutoInvoiceGeneral).mockReturnValue(query(general))
    vi.mocked(api.useGetChannelAutoInvoice).mockReturnValue(query(view()))
    vi.mocked(api.authorizeChannelAutoInvoice).mockResolvedValue(view({ enabled: true }) as never)
    await renderUi(() => <ChannelAutoInvoice accountId="acc-1" />)
    expect(await screen.findByText(AUTO_INVOICE.off)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: AUTO_INVOICE.start }))
    expect(screen.getByText(AUTO_INVOICE.effect)).toBeTruthy()
    fireEvent.change(screen.getByLabelText(/Teto do dia em notas/), { target: { value: '10' } })
    fireEvent.change(screen.getByLabelText(/Teto do dia em valor/), { target: { value: '5.000,50' } })
    fireEvent.click(screen.getByRole('button', { name: 'Autorizar' }))
    expect(await screen.findByText('Marque que você autoriza a emissão sem clique.')).toBeTruthy()
    expect(api.authorizeChannelAutoInvoice).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Autorizo emitir sozinho as notas dos pedidos pagos deste canal.' }))
    fireEvent.click(screen.getByRole('button', { name: 'Autorizar' }))
    await waitFor(() => expect(api.authorizeChannelAutoInvoice).toHaveBeenCalledWith('acc-1',
      { dailyCount: 10, dailyAmount: 5000.5, failureLimit: 3, accepted: true, termsHash: 'h1', version: 7 }))
  })

  it('sem fiscal.approve não oferece autorizar; ligada mostra o teto, o uso de hoje, Pausar e Desligar', async () => {
    vi.mocked(api.useGetChannelAutoInvoiceGeneral).mockReturnValue(query(general))
    vi.mocked(api.useGetChannelAutoInvoice).mockReturnValue(query(view({ canAuthorize: false })))
    const { unmount } = await renderUi(() => <ChannelAutoInvoice accountId="acc-1" />)
    expect(screen.queryByRole('button', { name: AUTO_INVOICE.start })).toBeNull()
    unmount()

    vi.mocked(api.useGetChannelAutoInvoice).mockReturnValue(query(view({
      enabled: true, authorizedBy: 'Ana', authorizedAt: '2026-12-12T12:00:00Z', dailyCount: 10, dailyAmount: 5000, todayCount: 2, todayAmount: 300, canAuthorize: false,
    })))
    vi.mocked(api.revokeChannelAutoInvoice).mockResolvedValue(view() as never)
    await renderUi(() => <ChannelAutoInvoice accountId="acc-1" />)
    expect(await screen.findByText(/Autorizada por Ana/)).toBeTruthy()
    expect(screen.getByText(/Teto do dia: 10 notas/)).toBeTruthy()
    expect(screen.getByText(/Hoje: 2 notas/)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Pausar' })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Desligar' }))
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Desligar' }))
    await waitFor(() => expect(api.revokeChannelAutoInvoice).toHaveBeenCalledWith('acc-1'))
  })
})
