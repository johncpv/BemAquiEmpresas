import { render, screen, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { SalesOrderDetail } from '@/api/generated/model'
import { Shipping } from './OrderPage'
import { orderShortages, shipByState, shortageFirst, timelineLabel } from './orders'

vi.mock('@/api/generated/bemaqui', () => ({}))

const now = new Date('2026-12-08T15:00:00Z') // 12h em São Paulo

function order(patch: Partial<SalesOrderDetail> = {}, delivery: Record<string, unknown> = {}): SalesOrderDetail {
  return {
    id: 'o1', number: 'PV-2026-0042', status: 'Paid', version: 1, customerName: 'Cliente', nextStep: 'Pick', problems: [], timeline: [],
    lines: [{ id: 'l1', lineNumber: 1, productId: 'p', itemId: 'i', description: 'Polia 200', unitCode: 'UN', quantity: 3, unitPrice: 10, discount: 0, total: 30, reserved: 1, priceListVersion: 1, shortage: 2 }],
    external: { source: 'canal-teste', number: '123', paid: true, paidAt: null, saleChannel: 'Marketplace', belowMinimum: false },
    delivery: { shippingAmount: 0, shippingMethod: null, shipBy: null, city: null, state: null, hasAddress: false, soldWithoutStock: false, withoutStockMovement: false, ...delivery },
    ...patch,
  } as unknown as SalesOrderDetail
}

describe('pedido de canal: envio, prazo e falta (MKT-00i2)', () => {
  it('"Despachar até" sempre com texto: atrasado, vence hoje, no prazo; enviado não tem prazo', () => {
    expect(shipByState('2026-12-08T14:00:00Z', 'Paid', now)).toEqual({ tone: 'crit', label: 'Atrasado' })
    expect(shipByState('2026-12-09T01:00:00Z', 'Paid', now)).toEqual({ tone: 'warn', label: 'Vence hoje' })
    expect(shipByState('2026-12-10T12:00:00Z', 'Paid', now)?.label).toBe('No prazo')
    expect(shipByState('2026-12-01T12:00:00Z', 'Shipped', now)).toBeNull()
    expect(shipByState(null, 'Paid', now)).toBeNull()
    // Revisão M1: o pedido enviado pelo canal não tem prazo nem "Atrasado" aqui.
    expect(shipByState('2026-12-08T14:00:00Z', 'Paid', now, true)).toBeNull()
  })

  it('faltas por produto: aberto pelo reservado, pago pela falta da baixa; o próximo passo é "Ver o que falta"', () => {
    const lines = [{ description: 'Polia', unitCode: 'UN', quantity: 3, reserved: 1, shortage: 0 }, { description: 'Cabo', unitCode: 'M', quantity: 2, reserved: 2, shortage: 1 }]
    expect(orderShortages('Open', lines)).toEqual([{ description: 'Polia', unitCode: 'UN', missing: 2 }])
    expect(orderShortages('Paid', lines)).toEqual([{ description: 'Cabo', unitCode: 'M', missing: 1 }])
    expect(orderShortages('Shipped', lines)).toEqual([])
    expect(shortageFirst([{}], { verb: 'Separar' })).toEqual({ verb: 'Ver o que falta', shortage: true })
    expect(shortageFirst([], { verb: 'Separar' })).toEqual({ verb: 'Separar' })
    expect(timelineLabel('delivery')).toBe('Entrega atualizada')
  })

  it('bloco Envio com frete, forma, prazo atrasado, cidade e UF e "Vendido sem saldo" com o que falta', () => {
    render(<Shipping now={now} order={order({}, { shippingAmount: 25.5, shippingMethod: 'Mail', shipBy: '2026-12-08T10:00:00Z', city: 'Campinas', state: 'SP', hasAddress: true, soldWithoutStock: true })} />)
    const block = screen.getByRole('region', { name: 'Envio' })
    expect(block.className).toContain('border-l-crit')
    expect(within(block).getByText('Atrasado')).toBeTruthy()
    expect(within(block).getByText('Correio')).toBeTruthy()
    expect(within(block).getByText('Campinas / SP')).toBeTruthy()
    expect(within(block).getByText('Vendido sem saldo')).toBeTruthy()
    expect(within(block).getByRole('list', { name: 'O que falta' }).textContent).toContain('Falta 2 UN de Polia 200')
  })

  it('vazio: sem frete, sem endereço, e o pedido do centro do canal avisa que não baixa o estoque', () => {
    render(<Shipping now={now} order={order({}, { withoutStockMovement: true })} />)
    expect(screen.getByText('Sem frete')).toBeTruthy()
    expect(screen.getByText('A fonte não informou o endereço de entrega')).toBeTruthy()
    expect(screen.getByText('Enviado pelo canal: não baixa o seu estoque')).toBeTruthy()
    expect(screen.queryByText('Vendido sem saldo')).toBeNull()
    expect(screen.getByText('Acompanhe no canal')).toBeTruthy()
    expect(screen.queryByText('Atrasado')).toBeNull()
  })

  it('frete acima do valor dos itens só marca para conferir', () => {
    render(<Shipping now={now} order={order({}, { shippingAmount: 60, shippingAboveItems: true })} />)
    expect(screen.getByText('Frete acima do valor dos itens')).toBeTruthy()
  })

  it('pedido que não é de canal não tem o bloco', () => {
    const { container } = render(<Shipping now={now} order={order({ delivery: null } as Partial<SalesOrderDetail>)} />)
    expect(container.textContent).toBe('')
  })
})
