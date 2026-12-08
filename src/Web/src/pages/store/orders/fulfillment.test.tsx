import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { SalesOrderDetail } from '@/api/generated/model'
import { DeliverDialog, PickDialog, ShipDialog } from './OrderDialogs'
import { Delivery } from './OrderPage'
import { cancelsWithRefund, fulfillmentAction, nextStepLabel, stalledTone, statusChip, timelineLabel } from './orders'

const api = vi.hoisted(() => ({
  pickSalesOrder: vi.fn(async () => ({ status: 'Picked' })),
  shipSalesOrder: vi.fn(async () => ({ status: 'Shipped' })),
  deliverSalesOrder: vi.fn(async () => ({ status: 'Delivered' })),
}))

vi.mock('@/api/generated/bemaqui', () => ({
  ...api,
  getDownloadSalesOrderPickingListUrl: (id: string) => `/api/v1/sales/orders/${id}/picking-list.pdf`,
}))

const fulfillment = { shippingMethod: null, trackingCode: null, withoutInvoiceReason: null, pickedAt: null, shippedAt: null, deliveredAt: null, canPick: true, pickBlockedReason: null }

function order(patch: Partial<SalesOrderDetail> = {}): SalesOrderDetail {
  return {
    id: 'o1', number: 'PV-2026-0007', status: 'Paid', version: 7, stockLocationName: 'Loja', customerName: 'Cliente', nextStep: 'Pick', problems: [], timeline: [],
    lines: [{ id: 'l1', lineNumber: 1, productId: 'p', itemId: 'i', description: 'Peça azul', unitCode: 'UN', quantity: 2, unitPrice: 10, discount: 0, total: 20, reserved: 0, priceListVersion: 1, shortage: 0 }],
    fulfillment,
    ...patch,
  } as unknown as SalesOrderDetail
}

describe('pedido: separação, envio e entrega (VND-02b-1)', () => {
  it('próximo passo, chips, linha do tempo e "pago em diante"', () => {
    expect(fulfillmentAction('Paid')).toEqual({ verb: 'Separar', dialog: 'pick' })
    expect(fulfillmentAction('Invoiced')?.verb).toBe('Informar envio')
    expect(fulfillmentAction('Shipped')?.verb).toBe('Confirmar entrega')
    expect(fulfillmentAction('Delivered')).toBeNull()
    expect(nextStepLabel('Ship')).toBe('Informar envio')
    expect(statusChip('Picked')).toEqual({ label: 'Separado', tone: 'info' })
    expect(statusChip('Delivered').label).toBe('Entregue')
    expect(timelineLabel('deliver_counter')).toBe('Entregue no balcão')
    expect(cancelsWithRefund('Picked')).toBe(true)
    expect(cancelsWithRefund('Shipped')).toBe(false)
    expect([stalledTone(null), stalledTone(1), stalledTone(2), stalledTone(5)]).toEqual([null, null, 'warn', 'crit'])
  })

  it('aba Entrega vazia oferece "Separar" e mostra o motivo do bloqueio', () => {
    const onPick = vi.fn()
    render(<Delivery order={order({ fulfillment: { ...fulfillment, canPick: false, pickBlockedReason: 'Falta saldo de 1 item no local do pedido.' } })} canEdit onPick={onPick} />)
    expect(screen.getByText('Nada separado ainda. Separe o pedido para começar.')).toBeTruthy()
    expect(screen.getByRole('alert').textContent).toContain('Falta saldo')
    fireEvent.click(screen.getByRole('button', { name: 'Separar' }))
    expect(onPick).toHaveBeenCalled()
  })

  it('aba Entrega do enviado mostra forma, rastreio e o motivo de seguir sem nota', () => {
    render(<Delivery order={order({ status: 'Shipped', fulfillment: { ...fulfillment, canPick: false, shippingMethod: 'Carrier', trackingCode: 'TRK1', withoutInvoiceReason: 'Nota depois', pickedAt: '2026-12-07T12:00:00Z', shippedAt: '2026-12-07T13:00:00Z' } })} canEdit onPick={vi.fn()} />)
    expect(screen.getByText('Transportadora')).toBeTruthy()
    expect(screen.getByText('TRK1')).toBeTruthy()
    expect(screen.getByText('Nota depois')).toBeTruthy()
    expect(screen.getByText('Peça azul')).toBeTruthy()
  })

  it('"Separar" com falta fica bloqueado; sem falta, confirma com a versão lida', async () => {
    const onDone = vi.fn()
    const { unmount } = render(<PickDialog order={order({ fulfillment: { ...fulfillment, canPick: false, pickBlockedReason: 'Falta saldo de 1 item.' }, lines: [{ ...order().lines[0], shortage: 1 }] })} open onOpenChange={vi.fn()} onDone={onDone} />)
    expect(screen.getAllByText(/Falta saldo de 1 item\./).length).toBeGreaterThan(0)
    expect(screen.getByText('Falta 1 UN')).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Separado' }) as HTMLButtonElement).disabled).toBe(true)
    unmount()

    render(<PickDialog order={order()} open onOpenChange={vi.fn()} onDone={onDone} />)
    expect(screen.getByRole('button', { name: /Imprimir lista/ })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Separado' }))
    await waitFor(() => expect(api.pickSalesOrder).toHaveBeenCalledWith('o1', { version: 7 }))
    expect(onDone).toHaveBeenCalled()
  })

  it('"Informar envio" do faturado manda a forma e o rastreio, sem motivo', async () => {
    render(<ShipDialog order={order({ status: 'Invoiced' })} open onOpenChange={vi.fn()} onDone={vi.fn()} />)
    fireEvent.change(screen.getByLabelText(/Forma de envio/), { target: { value: 'Mail' } })
    fireEvent.change(screen.getByLabelText('Código de rastreio'), { target: { value: ' TRK9 ' } })
    fireEvent.click(screen.getByRole('button', { name: 'Informar envio' }))
    await waitFor(() => expect(api.shipSalesOrder).toHaveBeenCalledWith('o1', { version: 7, shippingMethod: 'Mail', trackingCode: 'TRK9', withoutInvoiceReason: null }))
  })

  it('"Entregar no balcão" do faturado vai com atCounter', async () => {
    render(<DeliverDialog order={order({ status: 'Invoiced' })} open onOpenChange={vi.fn()} onDone={vi.fn()} atCounter />)
    fireEvent.click(screen.getByRole('button', { name: 'Entregar no balcão' }))
    await waitFor(() => expect(api.deliverSalesOrder).toHaveBeenCalledWith('o1', { version: 7, atCounter: true, withoutInvoiceReason: null }))
  })
})
