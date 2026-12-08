import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { describe, expect, it, vi } from 'vitest'
import type { SalesOrderDetail, SalesOrderInvoiceView } from '@/api/generated/model'
import { DeliverDialog, ShipDialog } from './OrderDialogs'
import { OrderInvoiceTab } from './OrderInvoiceTab'
import { fulfillmentAction, INVOICE_BANDS, isAccessKey, nextStepLabel, statusChip, timelineLabel } from './orders'

const api = vi.hoisted(() => ({
  shipSalesOrder: vi.fn(async () => ({ status: 'Shipped' })),
  deliverSalesOrder: vi.fn(async () => ({ status: 'Delivered' })),
  createSalesOrderInvoice: vi.fn(async () => ({ id: 'n2' })),
  registerOutsideSalesOrderInvoice: vi.fn(async () => ({ id: 'n3' })),
}))

vi.mock('@/api/generated/bemaqui', () => ({
  ...api,
  getDownloadSalesOrderPickingListUrl: (id: string) => `/api/v1/sales/orders/${id}/picking-list.pdf`,
  getDownloadOutgoingInvoiceXmlUrl: (id: string) => `/api/v1/fiscal/outgoing-invoices/${id}/xml`,
  getDownloadOutgoingInvoiceDanfeUrl: (id: string) => `/api/v1/fiscal/outgoing-invoices/${id}/danfe`,
}))

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useNavigate: () => vi.fn(),
  Link: ({ to, params, children, ...rest }: { to: string; params?: { id?: string }; children: ReactNode }) => <a href={to.replace('$id', params?.id ?? '')} {...rest}>{children}</a>,
}))

const KEY = '35261212345678000195550010000000421000000421'

function invoice(patch: Partial<SalesOrderInvoiceView> = {}): SalesOrderInvoiceView {
  return {
    fiscalReleased: true, shipWithoutInvoiceEnabled: false, invoiceId: 'n1', status: 'Draft', label: null, series: null, number: null, accessKey: null, issuedOn: null,
    totalAmount: 160, environment: 'Production', attempt: 1, cancellationDeadline: null, issuedOutside: false, rejectionReason: null, calculationError: null,
    hasXml: false, hasDanfe: false, band: null, canViewFiles: true, canIssue: true, canCorrect: false, canNewInvoice: false, canRegisterOutside: true,
    canShipWithoutInvoice: false, withoutInvoiceRefusal: null, invoiceVersion: 1,
    ...patch,
  } as SalesOrderInvoiceView
}

function order(patch: Partial<SalesOrderDetail> = {}): SalesOrderDetail {
  return { id: 'o1', number: 'PV-2026-0012', status: 'Picked', version: 9, lines: [], problems: [], timeline: [], invoice: invoice(), ...patch } as unknown as SalesOrderDetail
}

describe('pedido: nota da venda (VND-02b-2)', () => {
  it('próximo passo: separado emite a nota; sem nota liberada, "Enviar sem nota"; faturado informa o envio', () => {
    expect(fulfillmentAction('Picked', { canIssue: true, canShipWithoutInvoice: true })).toEqual({ verb: 'Emitir nota', dialog: 'invoice' })
    expect(fulfillmentAction('Picked', { canIssue: false, canShipWithoutInvoice: true })).toEqual({ verb: 'Enviar sem nota', dialog: 'ship' })
    expect(fulfillmentAction('Picked', { canIssue: false, canShipWithoutInvoice: false })).toBeNull()
    expect(fulfillmentAction('Invoiced')).toEqual({ verb: 'Informar envio', dialog: 'ship' })
    expect(nextStepLabel('IssueInvoice')).toBe('Emitir nota')
    expect(statusChip('Invoiced').label).toBe('Faturado')
    expect(timelineLabel('uninvoice')).toBe('Nota cancelada: pedido voltou a separado')
    expect([isAccessKey(KEY), isAccessKey(KEY.slice(1)), isAccessKey(`${KEY.slice(0, 20)} ${KEY.slice(20)}`)]).toEqual([true, false, true])
    // CNPJ alfanumérico (posições 7 a 20) vale; letra fora do CNPJ não.
    expect([isAccessKey(`${KEY.slice(0, 6)}12abc34d000199${KEY.slice(20)}`), isAccessKey(`A${KEY.slice(1)}`)]).toEqual([true, false])
    expect(INVOICE_BANDS.TestInvoice.tone).toBe('warn')
  })

  it('aba Nota do rascunho leva a "Emitir nota" no Fiscal; DANFE e XML só com a nota autorizada', () => {
    const { unmount } = render(<OrderInvoiceTab order={order()} onChanged={vi.fn()} />)
    expect(screen.getByRole('link', { name: 'Emitir nota' }).getAttribute('href')).toBe('/app/fiscal/saida/n1')
    expect(screen.queryByRole('button', { name: 'Baixar DANFE' })).toBeNull()
    unmount()

    render(<OrderInvoiceTab order={order({ status: 'Invoiced', invoice: invoice({ status: 'Authorized', label: 'NF-e 1/42', accessKey: KEY, hasXml: true, hasDanfe: true, canIssue: false, canRegisterOutside: false }) })} onChanged={vi.fn()} />)
    expect(screen.getByText('Autorizada')).toBeTruthy()
    expect(screen.getByText(KEY)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Baixar DANFE' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Baixar XML' })).toBeTruthy()
  })

  it('sem fiscal.view, o DANFE não aparece (traz CPF e endereço)', () => {
    render(<OrderInvoiceTab order={order({ status: 'Invoiced', invoice: invoice({ status: 'Authorized', hasXml: true, hasDanfe: true, canViewFiles: false, canIssue: false }) })} onChanged={vi.fn()} />)
    expect(screen.queryByRole('button', { name: 'Baixar DANFE' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Baixar XML' })).toBeNull()
  })

  it('rejeitada mostra o motivo da SEFAZ e "Corrigir nota"; cancelada oferece "Nova nota"', async () => {
    const onChanged = vi.fn()
    const { unmount } = render(<OrderInvoiceTab order={order({ invoice: invoice({ status: 'Rejected', band: 'Rejected', rejectionReason: 'CPF do destinatário inválido', canIssue: false, canCorrect: true, canRegisterOutside: false }) })} onChanged={onChanged} />)
    expect(screen.getByRole('status').textContent).toContain('CPF do destinatário inválido')
    expect(screen.getByRole('link', { name: 'Corrigir nota' })).toBeTruthy()
    unmount()

    render(<OrderInvoiceTab order={order({ invoice: invoice({ status: 'Cancelled', canIssue: false, canNewInvoice: true }) })} onChanged={onChanged} />)
    fireEvent.click(screen.getByRole('button', { name: 'Nova nota' }))
    await waitFor(() => expect(api.createSalesOrderInvoice).toHaveBeenCalledWith('o1'))
    expect(onChanged).toHaveBeenCalled()
  })

  it('"Nota informada por fora" exige a chave de 44 números e manda série, número e data', async () => {
    render(<OrderInvoiceTab order={order()} onChanged={vi.fn()} />)
    fireEvent.click(screen.getByRole('button', { name: 'Nota informada por fora' }))
    fireEvent.change(screen.getByLabelText(/^Número/), { target: { value: '42' } })
    fireEvent.change(screen.getByLabelText(/^Chave de acesso/), { target: { value: '123' } })
    expect((screen.getByRole('button', { name: 'Informar nota' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText(/^Chave de acesso/), { target: { value: KEY } })
    fireEvent.click(screen.getByRole('button', { name: 'Informar nota' }))
    await waitFor(() => expect(api.registerOutsideSalesOrderInvoice).toHaveBeenCalledWith('o1', expect.objectContaining({ series: 1, number: 42, accessKey: KEY })))
  })

  it('"Enviar sem nota" do separado exige o motivo', async () => {
    render(<ShipDialog order={order()} open onOpenChange={vi.fn()} onDone={vi.fn()} />)
    const send = screen.getByRole('button', { name: 'Enviar sem nota' }) as HTMLButtonElement
    expect(send.disabled).toBe(true)
    fireEvent.change(screen.getByRole('textbox', { name: /Motivo de enviar sem nota/ }), { target: { value: ' Cliente sem CPF ' } })
    fireEvent.click(send)
    await waitFor(() => expect(api.shipSalesOrder).toHaveBeenCalledWith('o1', { version: 9, shippingMethod: 'OwnDelivery', trackingCode: null, withoutInvoiceReason: 'Cliente sem CPF' }))
  })

  it('"Entregar sem nota" no balcão do separado exige o motivo', async () => {
    render(<DeliverDialog order={order()} open onOpenChange={vi.fn()} onDone={vi.fn()} atCounter />)
    expect((screen.getByRole('button', { name: 'Entregar sem nota' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByRole('textbox', { name: /Motivo de entregar sem nota/ }), { target: { value: 'Retirou agora' } })
    fireEvent.click(screen.getByRole('button', { name: 'Entregar sem nota' }))
    await waitFor(() => expect(api.deliverSalesOrder).toHaveBeenCalledWith('o1', { version: 9, atCounter: true, withoutInvoiceReason: 'Retirou agora' }))
  })
})
