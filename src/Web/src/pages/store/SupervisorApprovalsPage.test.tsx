import { cleanup, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { SupervisorApprovalReport, SupervisorApprovalRow } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { SupervisorApprovalsPage } from './SupervisorApprovalsPage'

const row = (over: Partial<SupervisorApprovalRow>): SupervisorApprovalRow => ({
  id: 'a1', approvedAt: '2026-12-20T14:00:00Z', storeId: 'l1', storeName: 'Loja Centro', registerNumber: 1, action: 'CancelItem', actionLabel: 'Cancelamento de item',
  operatorId: 'o1', operatorName: 'Ana Caixa', supervisorId: 's1', supervisorName: 'Sofia Supervisora', reason: 'Cliente desistiu', saleId: 'v1', beforeAmount: 20, afterAmount: 0,
  used: true, refundReference: null, saleNumber: '001-01-000007', ...over,
})

const report: SupervisorApprovalReport = {
  rows: [row({}), row({ id: 'a2', saleId: 'v2', saleNumber: null, used: false })], byOperator: [], bySupervisor: [], byAction: [], truncated: false,
}

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetSupervisorApprovals: () => ({ data: report, isPending: false, isError: false }),
  useGetBelowCostSalesReport: () => ({ data: undefined, isPending: false, isError: false }),
  useListStores: () => ({ data: [] }),
}))
vi.mock('@/pages/use-can', () => ({ useCan: () => false }))
vi.mock('@/shell/PageHeading', () => ({ PageHeading: ({ title }: { title: string }) => <h1>{title}</h1> }))

afterEach(cleanup)

describe('Loja → Aprovações de supervisor (CX-04)', () => {
  it('mostra o número da venda com o link para a trilha e o traço quando a venda não chegou; o filtro tem todos os tipos', async () => {
    renderWithRouter(() => <SupervisorApprovalsPage />)
    const link = await screen.findByRole('link', { name: '001-01-000007' })
    expect(link.getAttribute('href')).toBe('/app/loja/vendas/v1')
    expect(screen.getAllByRole('link')).toHaveLength(1)
    expect(screen.getByTitle('A venda ainda não chegou do caixa, ou foi descartada antes de concluir.').textContent).toBe('—')
    const types = [...screen.getByLabelText('Tipo').querySelectorAll('option')].map((o) => o.textContent)
    expect(types).toEqual(['Todos os tipos', 'Desconto acima do limite', 'Troca de preço', 'Cancelamento de item', 'Cancelamento de venda', 'Devolução', 'Reemissão do vale-troca', 'Descarte de venda', 'Encerramento de turno'])
  })
})
