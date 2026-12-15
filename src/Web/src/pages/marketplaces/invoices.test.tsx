import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelInvoicePreview, ChannelOrderListItem } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelOrderInvoice } from './ChannelOrderInvoice'
import { IssueAll, StageBar, StageOrders } from './ChannelOrderStages'
import { ApiError } from '@/api/http'
import { DESKTOP_ONLY, EXTERNAL, IN_CHANNEL_HINT, issueEffect, issueSummary, issueVerb, RESEND } from './invoices'

const perms = vi.hoisted(() => ({ granted: new Set<string>() }))
vi.mock('@/pages/use-can', () => ({ useCan: (p: string) => perms.granted.has(p) }))
vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelOrderStages: vi.fn(),
  useListChannelOrdersByStage: vi.fn(),
  previewChannelOrderInvoices: vi.fn(),
  issueChannelOrderInvoices: vi.fn(),
  resendChannelOrderInvoice: vi.fn(),
  sendChannelOrderExternalInvoice: vi.fn(),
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

afterEach(() => {
  vi.clearAllMocks()
  perms.granted.clear()
})

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider>{ui()}</ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

const order = (over: Partial<ChannelOrderListItem> = {}): ChannelOrderListItem => ({
  id: 'o-1', accountId: 'acc-1', accountName: 'Loja Teste', channel: 'test', channelName: 'Canal Teste', externalId: '2000001', status: 'Paid', paidInChannel: true, total: 150,
  orderedAt: '2026-12-08T12:00:00Z', importState: 'Imported', reasons: [], salesOrderId: 'so-1', buyer: 'CO***', pendingKinds: [], salesOrderPaid: true, canRetry: false,
  fulfillment: 'Seller', shipBy: '2026-12-10T12:00:00Z', cartSize: 1, buyerCity: null, buyerState: null, hasGenericLine: false, critical: false, stage: 'ToInvoice',
  invoiceSendStatus: null, invoiceSentAt: null, ...over,
} as ChannelOrderListItem)

const preview: ChannelInvoicePreview = {
  items: [
    { channelOrderId: 'o-1', externalId: '2000001', invoiceId: 'n-1', version: 3, total: 150, ok: true, reason: null, action: null, link: null },
    { channelOrderId: 'o-2', externalId: '2000002', invoiceId: null, version: 0, total: 90, ok: false, reason: 'Troque o produto genérico pelo real antes de emitir a nota.', action: 'Trocar o produto genérico pelo real', link: null },
  ],
  readyCount: 1, readyTotal: 150, stopped: false, stopReason: null, max: 50,
}

describe('Etapas da lista de pedidos (MKT-00p CA 3)', () => {
  it('mostra cada etapa com a contagem e troca a etapa', async () => {
    vi.mocked(api.useGetChannelOrderStages).mockReturnValue(query({ toPick: 2, toInvoice: 12, awaitingChannel: 3, toLabel: 1, blocked: 0, max: 50 }))
    const onChange = vi.fn()
    await renderUi(() => <StageBar accountId="acc-1" onChange={onChange} />)
    fireEvent.click(screen.getByRole('button', { name: /Emitir nota \(12\)/ }))
    expect(onChange).toHaveBeenCalledWith('ToInvoice')
    expect(screen.getByRole('button', { name: /Aguardando o canal aceitar a nota \(3\)/ })).not.toBeNull()
  })

  it('sem fiscal.create, "Emitir todas" não aparece; vazio diz "Nada para emitir agora."', async () => {
    vi.mocked(api.useListChannelOrdersByStage).mockReturnValue(query({ items: [order()], page: 1, pageSize: 20, total: 1 }))
    await renderUi(() => <StageOrders accountId="acc-1" stage="ToInvoice" page={1} onPage={vi.fn()} />)
    expect(screen.queryByRole('button', { name: /Emitir todas/ })).toBeNull()

    vi.mocked(api.useListChannelOrdersByStage).mockReturnValue(query({ items: [], page: 1, pageSize: 20, total: 0 }))
    await renderUi(() => <StageOrders accountId="acc-1" stage="ToInvoice" page={1} onPage={vi.fn()} />)
    expect(screen.getByText('Nada para emitir agora.')).not.toBeNull()
  })

  it('no celular, "Emitir todas" fica no computador', async () => {
    perms.granted.add('fiscal.create')
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useListChannelOrdersByStage).mockReturnValue(query({ items: [order()], page: 1, pageSize: 20, total: 1 }))
    await renderUi(() => <StageOrders accountId="acc-1" stage="ToInvoice" page={1} onPage={vi.fn()} />)
    expect(screen.getByText(new RegExp(DESKTOP_ONLY))).not.toBeNull()
    expect(screen.queryByRole('button', { name: /Emitir todas/ })).toBeNull()
    vi.mocked(useMediaQuery).mockReturnValue(false)
  })

  it('com linhas marcadas, o botão mostra o número marcado', async () => {
    perms.granted.add('fiscal.create')
    vi.mocked(api.useListChannelOrdersByStage).mockReturnValue(query({ items: [order(), order({ id: 'o-2', externalId: '2000002' })], page: 1, pageSize: 20, total: 2 }))
    await renderUi(() => <StageOrders accountId="acc-1" stage="ToInvoice" page={1} onPage={vi.fn()} />)
    expect(screen.getByRole('button', { name: 'Emitir todas (2)' })).not.toBeNull()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Marcar o pedido 2000002' }))
    expect(screen.getByRole('button', { name: 'Emitir selecionadas (1)' })).not.toBeNull()
  })
})

describe('"Emitir todas (N)" (MKT-00p CA 5 a 8)', () => {
  it('prévia sem emitir, uma confirmação com o efeito e "Emitir 1 nota", e o resultado anunciado', async () => {
    vi.mocked(api.previewChannelOrderInvoices).mockResolvedValue(preview as never)
    vi.mocked(api.issueChannelOrderInvoices).mockResolvedValue({
      items: [{ channelOrderId: 'o-1', externalId: '2000001', outcome: 'Authorized', label: 'NF-e 1/7', message: 'Autorizada.' }],
      authorized: 1, processing: 0, failed: 0, stopped: false, stopReason: null,
    } as never)
    const onDone = vi.fn(async () => undefined)
    await renderUi(() => <IssueAll ids={['o-1', 'o-2']} selected={false} onDone={onDone} />)
    fireEvent.click(screen.getByRole('button', { name: 'Emitir todas (2)' }))

    const dialog = await screen.findByRole('alertdialog')
    expect(api.previewChannelOrderInvoices).toHaveBeenCalledWith({ orderIds: ['o-1', 'o-2'] })
    expect(api.issueChannelOrderInvoices).not.toHaveBeenCalled()
    expect(dialog.textContent).toContain(issueEffect(1, 150))
    expect(within(dialog).getByText(/Troque o produto genérico pelo real antes de emitir a nota/)).not.toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: issueVerb(1) }))

    await waitFor(() => expect(api.issueChannelOrderInvoices).toHaveBeenCalledWith({ items: [{ orderId: 'o-1', invoiceId: 'n-1', version: 3 }] }))
    const status = await screen.findByRole('status')
    await waitFor(() => expect(status.textContent).toContain(issueSummary(1, 0, 0, false)))
    expect(onDone).toHaveBeenCalled()
  })

  it('com o emissor fora, a confirmação fica bloqueada e diz por quê', async () => {
    vi.mocked(api.previewChannelOrderInvoices).mockResolvedValue({ ...preview, stopped: true, stopReason: 'O emissor fiscal não está configurado.' } as never)
    await renderUi(() => <IssueAll ids={['o-1']} selected={false} onDone={vi.fn()} />)
    fireEvent.click(screen.getByRole('button', { name: 'Emitir todas (1)' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText('O emissor fiscal não está configurado.')).not.toBeNull()
    expect((within(dialog).getByRole('button', { name: issueVerb(1) }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('resumo do resultado: emitidas, com problema e parada', () => {
    expect(issueSummary(10, 0, 2, false)).toBe('10 notas emitidas. 2 com problema: veja abaixo.')
    expect(issueSummary(3, 1, 0, true, 'a SEFAZ não respondeu')).toBe('3 notas emitidas. 1 em processamento. A emissão parou: a SEFAZ não respondeu.')
  })
})

describe('Nota no canal (MKT-00p CA 14)', () => {
  it('recusada: mostra o motivo e "Reenviar nota" para quem edita', async () => {
    perms.granted.add('marketplaces.edit')
    vi.mocked(api.resendChannelOrderInvoice).mockResolvedValue({} as never)
    const onDone = vi.fn(async () => undefined)
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={onDone}
      invoice={{ invoiceId: 'n-1', accessKey: '3'.repeat(44), sendStatus: 'Failed', sentAt: null, acceptedAt: null, sendError: 'A nota não confere com o pedido.', receivesInvoice: true }} />)
    expect(screen.getByText('Nota não entregue ao canal')).not.toBeNull()
    expect(screen.getByText('A nota não confere com o pedido.')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: RESEND }))
    await waitFor(() => expect(api.resendChannelOrderInvoice).toHaveBeenCalledWith('o-1'))
    expect(onDone).toHaveBeenCalled()
  })

  it('sem marketplaces.edit não há "Reenviar nota"; sem nota, nada aparece', async () => {
    const { container } = await renderUi(() => <div>
      <ChannelOrderInvoice channelOrderId="o-1" onDone={vi.fn()} invoice={{ invoiceId: 'n-1', accessKey: null, sendStatus: 'Failed', sentAt: null, acceptedAt: null, sendError: null, receivesInvoice: true }} />
      <ChannelOrderInvoice channelOrderId="o-2" onDone={vi.fn()} invoice={null} />
    </div>)
    expect(screen.queryByRole('button', { name: RESEND })).toBeNull()
    expect(container.querySelectorAll('section[aria-label="Nota no canal"]')).toHaveLength(1)
  })
})

describe('Nota no canal: motivos e próximo passo (MKT-01f CA 14)', () => {
  it('mais de um envio: o motivo e a instrução, sem "Reenviar nota"', async () => {
    perms.granted.add('marketplaces.edit')
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={vi.fn()}
      invoice={{ invoiceId: 'n-1', accessKey: null, sendStatus: 'InChannel', sentAt: null, acceptedAt: null, sendError: 'Pedido com mais de um envio: envie a nota no Mercado Livre (abre em outra aba).', receivesInvoice: true }} />)
    expect(screen.getByText('Envie a nota no canal')).not.toBeNull()
    expect(screen.getByText('Pedido com mais de um envio: envie a nota no Mercado Livre (abre em outra aba).')).not.toBeNull()
    expect(screen.getByText(IN_CHANNEL_HINT)).not.toBeNull()
    expect(screen.queryByRole('button', { name: RESEND })).toBeNull()
  })

  it('aceita pelo canal: o próximo passo é "Imprimir etiqueta"', async () => {
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={vi.fn()}
      invoice={{ invoiceId: 'n-1', accessKey: null, sendStatus: 'Accepted', sentAt: '2026-12-14T12:00:00Z', acceptedAt: '2026-12-14T12:05:00Z', sendError: null, receivesInvoice: true }} />)
    expect(screen.getByText('Nota aceita pelo canal')).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Próximo passo: Imprimir etiqueta' })).not.toBeNull()
  })
})

describe('Enviar o XML da nota (MKT-00p3 CA 17 a 20)', () => {
  const eligible = { invoiceId: null, accessKey: null, sendStatus: null, sentAt: null, acceptedAt: null, sendError: null, receivesInvoice: true, external: false, externalAt: null, canSendExternal: true }
  const xml = () => new File(['<nfeProc/>'], 'nota.xml', { type: 'application/xml' })

  it('envia o arquivo e recarrega o pedido', async () => {
    perms.granted.add('marketplaces.edit')
    vi.mocked(api.sendChannelOrderExternalInvoice).mockResolvedValue({} as never)
    const onDone = vi.fn(async () => undefined)
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={onDone} invoice={eligible} />)
    fireEvent.click(screen.getByRole('button', { name: EXTERNAL.send }))
    const form = screen.getByRole('form', { name: EXTERNAL.send })
    const file = xml()
    fireEvent.change(within(form).getByLabelText(EXTERNAL.file), { target: { files: [file] } })
    fireEvent.click(within(form).getByRole('button', { name: EXTERNAL.send }))
    await waitFor(() => expect(api.sendChannelOrderExternalInvoice).toHaveBeenCalledWith('o-1', { file, confirm: false, reason: undefined }))
    expect(onDone).toHaveBeenCalled()
  })

  it('diferente do pedido: lista as diferenças e, para quem emite notas, encaminha com o motivo', async () => {
    perms.granted.add('marketplaces.edit')
    perms.granted.add('fiscal.create')
    vi.mocked(api.sendChannelOrderExternalInvoice)
      .mockRejectedValueOnce(new ApiError(422, { code: 'external_invoice_differs', detail: 'A nota não confere com o pedido.', errors: { differences: ['O valor da nota (R$ 90,00) é diferente do total do pedido (R$ 150,00).'] } }))
      .mockResolvedValueOnce({} as never)
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={vi.fn(async () => undefined)} invoice={eligible} />)
    fireEvent.click(screen.getByRole('button', { name: EXTERNAL.send }))
    const form = screen.getByRole('form', { name: EXTERNAL.send })
    const file = xml()
    fireEvent.change(within(form).getByLabelText(EXTERNAL.file), { target: { files: [file] } })
    fireEvent.click(within(form).getByRole('button', { name: EXTERNAL.send }))
    expect(await screen.findByText(/é diferente do total do pedido/)).not.toBeNull()
    fireEvent.change(within(form).getByLabelText(new RegExp(`^${EXTERNAL.reason}`)), { target: { value: 'Frete cobrado na nota' } })
    fireEvent.click(within(form).getByRole('button', { name: EXTERNAL.confirm }))
    await waitFor(() => expect(api.sendChannelOrderExternalInvoice).toHaveBeenLastCalledWith('o-1', { file, confirm: true, reason: 'Frete cobrado na nota' }))
  })

  it('no celular, fica no computador', async () => {
    perms.granted.add('marketplaces.edit')
    vi.mocked(useMediaQuery).mockReturnValue(true)
    await renderUi(() => <ChannelOrderInvoice channelOrderId="o-1" onDone={vi.fn()} invoice={eligible} />)
    expect(screen.queryByRole('button', { name: EXTERNAL.send })).toBeNull()
    expect(screen.getByText(`${EXTERNAL.send}: ${DESKTOP_ONLY}`)).not.toBeNull()
    vi.mocked(useMediaQuery).mockReturnValue(false)
  })
})
