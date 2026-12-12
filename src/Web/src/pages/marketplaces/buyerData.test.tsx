import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { BuyerDataBlocks } from './BuyerDataBlocks'
import { BuyerDataRetention } from './BuyerDataRetention'
import { addressChanges, ASK_ACCESS, BUYER_ERROR, NEXT_ACCESS, NEXT_GROUP, NO_ADDRESS, PROTECTED_FULL, PROTECTED_SR, READ_LOGGED, retentionError } from './buyerData'

const perms = vi.hoisted(() => ({ granted: new Set<string>() }))
vi.mock('@/pages/use-can', () => ({ useCan: (p: string) => perms.granted.has(p) }))
vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelOrderBuyer: vi.fn(),
  useGetChannelOrderDelivery: vi.fn(),
  useGetBuyerDataRetention: vi.fn(),
  saveBuyerDataRetention: vi.fn(),
  updateChannelOrderDelivery: vi.fn(),
  printChannelOrderLabel: vi.fn(),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
}))

afterEach(() => { vi.clearAllMocks(); perms.granted.clear() })

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider>{ui()}</ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const query = <T,>(data: T | undefined, over: Record<string, unknown> = {}) =>
  ({ data, isPending: false, isError: false, refetch: vi.fn(), ...over }) as never

const delivery = {
  orderId: 'o-1', hasSalesOrder: true, recipient: 'Destinatário Teste', address: { zip: '01001000', street: 'Rua Teste', number: '10', complement: null, district: 'Centro', city: 'São Paulo', state: 'SP' },
  notes: null, documentMasked: '•••.•••.•••-09', canChange: true, purgedAt: null,
}

describe('Comprador e Entrega (MKT-00o CA 4, 5 e 14)', () => {
  it('sem as ações: "Dado protegido" lido como dado protegido e "Pedir a quem tem acesso", sem chamar as rotas', async () => {
    vi.mocked(api.useGetChannelOrderBuyer).mockReturnValue(query(undefined))
    vi.mocked(api.useGetChannelOrderDelivery).mockReturnValue(query(undefined))
    await renderUi(() => <BuyerDataBlocks channelOrderId="o-1" />)
    expect(screen.getAllByRole('img', { name: PROTECTED_SR }).length).toBe(2)
    expect(screen.getAllByText(PROTECTED_FULL).length).toBe(2)
    expect(screen.getAllByText(ASK_ACCESS).length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: /revelar/i })).toBeNull()
    expect(api.useGetChannelOrderBuyer).not.toHaveBeenCalled()
    expect(api.useGetChannelOrderDelivery).not.toHaveBeenCalled()
  })

  it('expedição: entrega completa com o documento mascarado, etiqueta e "Corrigir endereço" com o resumo antes de salvar', async () => {
    perms.granted.add('marketplaces.ship')
    vi.mocked(api.useGetChannelOrderDelivery).mockReturnValue(query(delivery))
    vi.mocked(api.updateChannelOrderDelivery).mockResolvedValue(delivery as never)
    await renderUi(() => <BuyerDataBlocks channelOrderId="o-1" />)
    expect(screen.getByText('Destinatário Teste')).not.toBeNull()
    expect(screen.getByText('•••.•••.•••-09')).not.toBeNull()
    expect(screen.getByText(READ_LOGGED)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Imprimir etiqueta' }).className).toContain('min-h-11')
    fireEvent.click(screen.getByRole('button', { name: 'Corrigir endereço' }))
    expect((screen.getByRole('button', { name: 'Salvar endereço' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText('Número'), { target: { value: '20' } })
    expect(screen.getByText('Número: 10 → 20')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Salvar endereço' }))
    await waitFor(() => expect(api.updateChannelOrderDelivery).toHaveBeenCalledWith('o-1', expect.objectContaining({ number: '20' })))
  })

  it('com "Ver dados do comprador": completo, "Cada visualização fica registrada", erro com "Tentar de novo" e vazio sem endereço', async () => {
    perms.granted.add('marketplaces.view_buyer_data')
    vi.mocked(api.useGetChannelOrderBuyer).mockReturnValue(query({
      orderId: 'o-1', externalId: '123', nickname: 'APELIDO', name: 'Nome Completo', document: '123.456.789-09', fiscalAddress: null, purgedAt: null, fiscalKept: false, purgeAfter: null,
    }))
    vi.mocked(api.useGetChannelOrderDelivery).mockReturnValue(query({ ...delivery, address: null, recipient: null }))
    await renderUi(() => <BuyerDataBlocks channelOrderId="o-1" />)
    expect(screen.getByText('Nome Completo')).not.toBeNull()
    expect(screen.getAllByText(READ_LOGGED).length).toBe(2)
    expect(screen.getAllByText(NO_ADDRESS).length).toBeGreaterThan(0)

    vi.mocked(api.useGetChannelOrderBuyer).mockReturnValue(query(undefined, { isError: true }))
    await renderUi(() => <BuyerDataBlocks channelOrderId="o-2" />)
    expect(screen.getByText(BUYER_ERROR)).not.toBeNull()
  })

  it('resumo do que muda só com os campos alterados', () => {
    const base = { recipient: 'A', zip: '01001000', street: 'Rua', number: '1', complement: '', district: 'Centro', city: 'São Paulo', state: 'SP' }
    expect(addressChanges(base, base)).toEqual([])
    expect(addressChanges(base, { ...base, complement: 'Casa 2' })).toEqual(['Complemento: — → Casa 2'])
  })
})

describe('Prazo para eliminar os dados do comprador (MKT-00o CA 6 e 14)', () => {
  const view = { days: 90, minDays: 30, maxDays: 365, defaultDays: 90, configured: false, effect: 'Pedidos cancelados sem nota perdem os dados do comprador 90 dias depois.', version: 0 }

  it('recusa fora da faixa, mostra o efeito e oferece o próximo passo e, na primeira vez, criar o grupo Expedição', async () => {
    perms.granted.add('marketplaces.edit')
    vi.mocked(api.useGetBuyerDataRetention).mockReturnValue(query(view))
    vi.mocked(api.saveBuyerDataRetention).mockResolvedValue({ ...view, days: 120, configured: true } as never)
    await renderUi(() => <BuyerDataRetention />)
    expect(screen.getByText(view.effect)).not.toBeNull()
    const input = screen.getByRole('spinbutton')
    fireEvent.change(input, { target: { value: '20' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar prazo' }))
    expect(screen.getByRole('alert').textContent).toBe('Informe de 30 a 365 dias.')
    expect(api.saveBuyerDataRetention).not.toHaveBeenCalled()

    fireEvent.change(input, { target: { value: '120' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar prazo' }))
    await waitFor(() => expect(api.saveBuyerDataRetention).toHaveBeenCalledWith({ days: 120, version: null }))
    expect(await screen.findByRole('button', { name: new RegExp(NEXT_ACCESS) })).not.toBeNull()
    expect(screen.getByRole('button', { name: new RegExp(NEXT_GROUP) })).not.toBeNull()
  })

  it('sem editar: só lê o prazo', async () => {
    vi.mocked(api.useGetBuyerDataRetention).mockReturnValue(query({ ...view, configured: true }))
    await renderUi(() => <BuyerDataRetention />)
    expect((screen.getByRole('spinbutton') as HTMLInputElement).disabled).toBe(true)
    expect(screen.queryByRole('button', { name: 'Salvar prazo' })).toBeNull()
    expect(retentionError(365, 30, 365)).toBeNull()
  })
})
