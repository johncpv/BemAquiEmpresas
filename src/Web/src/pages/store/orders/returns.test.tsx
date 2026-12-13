import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { describe, expect, it, vi } from 'vitest'
import type { OrderReturnsView, OrderReturnView } from '@/api/generated/model'
import { InvoiceStep, StockStep, WhatCameBack } from './OrderReturnPage'
import { OrderReturnsTab } from './OrderReturnsTab'
import { completeBody, effectSummary, manualItems, missingReason, RETURNS_EMPTY, RETURNS_ERROR, returnNextStepLabel } from './returns'

const api = vi.hoisted(() => ({
  registerSalesOrderReturn: vi.fn(async () => ({ id: 'r1' })),
  completeSalesOrderReturn: vi.fn(async () => ({ message: 'Entrada feita', nextStep: 'view_payouts', return: { effectSummary: 'ok' } })),
  discardSalesOrderReturn: vi.fn(),
  getGetSalesOrderReturnsQueryKey: (id: string) => [`/api/v1/sales/orders/${id}/returns`],
  useGetSalesOrderReturns: vi.fn(),
}))
vi.mock('@/api/generated/bemaqui', () => api)
vi.mock('@/pages/use-can', () => ({ useCan: () => true }))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ to, params, children, ...rest }: { to: string; params?: { id?: string }; children: ReactNode }) => <a href={to.replace('$id', params?.id ?? '')} {...rest}>{children}</a>,
}))

const view = (over: Partial<OrderReturnsView> = {}): OrderReturnsView => ({
  salesOrderId: 'o1', orderNumber: 'PV-2026-0042', saleId: 's1', saleNumber: 'V-1', available: true, unavailableReason: null, withoutStockMovement: false, withoutStockNotice: null,
  defaultLocationId: 'loc1', locations: [{ id: 'loc1', name: 'Depósito', isOrderLocation: true }, { id: 'loc2', name: 'Loja', isOrderLocation: false }],
  lines: [
    { saleLineId: 'l1', description: 'Luminária', unitCode: 'UN', sold: 3, returned: 0, returnable: 3, unitAmount: 60, kit: null, stockHandling: 'Stock' },
    { saleLineId: 'l2', description: 'Kit mesa', unitCode: 'UN', sold: 1, returned: 0, returnable: 1, unitAmount: 300, kit: [{ itemId: 'c1', description: 'Tampo', quantityPerKit: 1, stockHandling: 'Stock' }, { itemId: 'c2', description: 'Pé', quantityPerKit: 4, stockHandling: 'Stock' }], stockHandling: 'Stock' },
  ],
  invoice: { required: false, status: 'NotRequired', label: 'Sem nota', saleInvoiceId: null, canIssue: false }, open: null, returns: [],
  refundNotice: 'O reembolso é feito pelo canal. O efeito no dinheiro aparece no próximo repasse.', ...over,
}) as OrderReturnsView

const open = (lines: { saleLineId: string; description: string; quantity: number }[]): OrderReturnView => ({
  id: 'r1', number: 'DEV-2026-0001', status: 'Requested', total: 120, stockLocationId: null, stockLocationName: null, effectSummary: null, requestedAt: '2026-12-16T12:00:00Z', completedAt: null,
  lines: lines.map((l, i) => ({ id: `rl${i}`, saleLineId: l.saleLineId, description: l.description, quantity: l.quantity, amount: 60, destination: 'Restock', lossReason: null, lossLabel: null, note: null, stockNote: null, components: null })),
}) as OrderReturnView

const wrap = (ui: ReactNode) => <QueryClientProvider client={new QueryClient()}>{ui}</QueryClientProvider>

describe('devolução fora do caixa (MKT-00k2)', () => {
  it('resumo do efeito, motivo obrigatório e corpo de "Dar entrada" por linha e por componente', () => {
    const lines = [{ saleLineId: 'l1', description: 'Luminária', quantity: 3 }, { saleLineId: 'l3', description: 'Abajur', quantity: 1 }]
    const decisions = { l1: { restock: true, lossReason: null, note: '' }, l3: { restock: false, lossReason: 'Damaged' as const, note: '' } }
    expect(effectSummary(lines, decisions, 'Depósito')).toBe('3 unidades voltam ao estoque do Depósito. 1 não volta: avariada.')
    expect(missingReason(lines, { ...decisions, l3: { restock: false, lossReason: null, note: '' } })).toBe('Abajur: escolha o motivo de "Não volta".')
    expect(missingReason(lines, { ...decisions, l3: { restock: false, lossReason: 'Other', note: '' } })).toBe('Abajur: escreva o motivo de "Não volta".')
    expect(missingReason(lines, decisions)).toBeNull()
    const kit = { l2: { restock: true, lossReason: null, note: '', components: { c1: { restock: true, lossReason: null }, c2: { restock: false, lossReason: 'Incomplete' as const } } } }
    expect(completeBody('loc1', [{ saleLineId: 'l2' }], kit).lines[0]).toEqual({
      saleLineId: 'l2', restock: true, lossReason: null, note: null,
      components: [{ itemId: 'c1', restock: true, lossReason: null }, { itemId: 'c2', restock: false, lossReason: 'Incomplete' }],
    })
    // Revisão M1: no kit, o resumo é por componente (1 tampo volta, 4 pés não voltam); M2: lote ou série fica para o estoquista e não conta como entrada.
    const kitLines = [{ saleLineId: 'l2', description: 'Kit mesa', quantity: 1, kit: [{ itemId: 'c1', description: 'Tampo', quantityPerKit: 1, handling: 'Stock' }, { itemId: 'c2', description: 'Pé', quantityPerKit: 4, handling: 'Stock' }] }]
    expect(effectSummary(kitLines, kit, 'Depósito')).toBe('1 unidade volta ao estoque do Depósito. 4 não voltam: incompleta.')
    const lot = [...lines, { saleLineId: 'l4', description: 'Vinho safra', quantity: 2, handling: 'Manual' }, { saleLineId: 'l5', description: 'Montagem', quantity: 1, handling: 'None' }]
    expect(effectSummary(lot, decisions, 'Depósito')).toBe('3 unidades voltam ao estoque do Depósito. 1 não volta: avariada. 2 ficam para o estoquista lançar (lote ou série).')
    expect(manualItems(lot)).toEqual(['Vinho safra'])
    expect(effectSummary([{ saleLineId: 'l5', description: 'Montagem', quantity: 1, handling: 'None' }], {}, 'Depósito')).toBe('Nada entra no estoque.')
    expect([returnNextStepLabel('issue_return_invoice'), returnNextStepLabel('view_payouts')]).toEqual(['Emitir nota de devolução', 'Ver repasses'])
  })

  it('"O que voltou" vem marcado vindo da tarefa do canal e recusa acima do que pode voltar', async () => {
    const onRegistered = vi.fn()
    const { unmount } = render(<WhatCameBack view={view()} prefill onRegistered={onRegistered} />)
    expect((screen.getByLabelText('Quantidade que voltou de Luminária') as HTMLInputElement).value).toBe('3')
    fireEvent.change(screen.getByLabelText('Quantidade que voltou de Luminária'), { target: { value: '4' } })
    expect(screen.getByRole('alert').textContent).toContain('devolva até 3')
    expect((screen.getByRole('button', { name: 'Continuar' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText('Quantidade que voltou de Luminária'), { target: { value: '2' } })
    fireEvent.change(screen.getByLabelText('Quantidade que voltou de Kit mesa'), { target: { value: '' } })
    fireEvent.click(screen.getByRole('button', { name: 'Continuar' }))
    await waitFor(() => expect(api.registerSalesOrderReturn).toHaveBeenCalledWith('o1', { lines: [{ saleLineId: 'l1', quantity: 2 }] }))
    unmount()
    render(<WhatCameBack view={view()} prefill={false} onRegistered={onRegistered} />)
    expect((screen.getByLabelText('Quantidade que voltou de Luminária') as HTMLInputElement).value).toBe('')
  })

  it('"Estoque": o local vem do pedido, "Não volta" pede o motivo e só "Dar entrada" grava, com o resumo antes', async () => {
    const onDone = vi.fn()
    render(wrap(<StockStep view={view()} open={open([{ saleLineId: 'l1', description: 'Luminária', quantity: 2 }])} onDone={onDone} />))
    expect((screen.getByLabelText('Local de destino') as HTMLSelectElement).value).toBe('loc1')
    expect(screen.getAllByRole('status')[0].textContent).toBe('2 unidades voltam ao estoque do Depósito.')
    fireEvent.click(screen.getByRole('button', { name: 'Não volta' }))
    expect((screen.getByRole('button', { name: 'Dar entrada' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText('Motivo de não volta de Luminária'), { target: { value: 'Damaged' } })
    expect(screen.getAllByRole('status')[0].textContent).toBe('2 não voltam: avariada.')
    expect(api.completeSalesOrderReturn).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Dar entrada' }))
    const confirm = await screen.findAllByRole('button', { name: 'Dar entrada' })
    fireEvent.click(confirm[confirm.length - 1])
    await waitFor(() => expect(api.completeSalesOrderReturn).toHaveBeenCalledWith('o1', 'r1', expect.objectContaining({ locationId: 'loc1',
      lines: [expect.objectContaining({ saleLineId: 'l1', restock: false, lossReason: 'Damaged' })] })))
    await waitFor(() => expect(onDone).toHaveBeenCalled())
  })

  it('kit escolhe por componente; pedido enviado pelo canal não tem passo de estoque', () => {
    const { unmount } = render(wrap(<StockStep view={view()} open={open([{ saleLineId: 'l2', description: 'Kit mesa', quantity: 1 }])} onDone={vi.fn()} />))
    expect(screen.getByRole('group', { name: 'Destino de Tampo' })).toBeTruthy()
    expect(screen.getByRole('group', { name: 'Destino de Pé' })).toBeTruthy()
    unmount()
    render(wrap(<StockStep view={view({ withoutStockMovement: true, withoutStockNotice: 'Este pedido foi enviado pelo canal: a mercadoria não volta para o seu estoque por aqui.' })}
      open={open([{ saleLineId: 'l1', description: 'Luminária', quantity: 1 }])} onDone={vi.fn()} />))
    expect(screen.getAllByText(/não volta para o seu estoque por aqui/).length).toBeGreaterThan(0)
    expect(screen.queryByLabelText('Local de destino')).toBeNull()
    expect(screen.getByRole('button', { name: 'Concluir devolução' })).toBeTruthy()
  })

  it('"Nota de devolução" aparece só com nota autorizada e depois da entrada, e leva ao Fiscal', () => {
    const { container } = render(<InvoiceStep view={view()} />)
    expect(container.textContent).toBe('')
    const invoice = { required: true, status: 'Pending', label: 'Emita ou confira no Fiscal', saleInvoiceId: 'nf1', canIssue: true }
    const before = render(<InvoiceStep view={view({ invoice: { ...invoice, status: 'Waiting', label: 'Depois da entrada' } })} />)
    expect(before.container.textContent).toBe('')
    const done = { ...open([{ saleLineId: 'l1', description: 'Luminária', quantity: 1 }]), status: 'Completed' } as OrderReturnView
    render(<InvoiceStep view={view({ invoice, returns: [done] })} />)
    expect(screen.getByText('Emita ou confira no Fiscal')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Abrir no Fiscal' }).getAttribute('href')).toBe('/app/fiscal/saida/nf1')
  })

  it('aba Devoluções: carregando, vazio com "Registrar devolução", erro com "Tentar de novo" e a lista', () => {
    const refetch = vi.fn()
    api.useGetSalesOrderReturns.mockReturnValue({ isPending: false, isError: true, data: undefined, refetch })
    const { unmount } = render(<OrderReturnsTab orderId="o1" />)
    expect(screen.getByText(RETURNS_ERROR)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
    unmount()

    api.useGetSalesOrderReturns.mockReturnValue({ isPending: false, isError: false, data: view(), refetch })
    const empty = render(<OrderReturnsTab orderId="o1" />)
    expect(screen.getByText(RETURNS_EMPTY)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Registrar devolução' }).getAttribute('href')).toBe('/app/loja/pedidos/o1/devolucao')
    empty.unmount()

    const done = { ...open([{ saleLineId: 'l1', description: 'Luminária', quantity: 1 }]), status: 'Completed', completedAt: '2026-12-16T13:00:00Z', effectSummary: '1 unidade volta ao estoque do Depósito.' } as OrderReturnView
    api.useGetSalesOrderReturns.mockReturnValue({ isPending: false, isError: false, data: view({ returns: [done] }), refetch })
    render(<OrderReturnsTab orderId="o1" />)
    expect(screen.getByText('Concluída')).toBeTruthy()
    expect(screen.getByText('1 unidade volta ao estoque do Depósito.')).toBeTruthy()
  })
})
