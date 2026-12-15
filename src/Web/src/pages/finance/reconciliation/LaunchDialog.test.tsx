import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { LaunchDialog } from './LaunchDialog'
import { launchKeyword } from './reconciliation'

const api = vi.hoisted(() => ({ launch: vi.fn(), chart: vi.fn(), suppliers: vi.fn(), customers: vi.fn(), centers: vi.fn() }))
vi.mock('@/api/generated/bemaqui', async () => {
  const { useQuery } = await import('@tanstack/react-query')
  return {
    useListAccounts: () => useQuery({ queryKey: ['chart'], queryFn: () => api.chart() }),
    useListCostCenters: () => useQuery({ queryKey: ['centers'], queryFn: () => api.centers() }),
    useListFinanceSuppliers: () => useQuery({ queryKey: ['suppliers'], queryFn: () => api.suppliers() }),
    useListFinanceCustomers: () => useQuery({ queryKey: ['customers'], queryFn: () => api.customers() }),
    createLaunchFromLine: (...args: unknown[]) => api.launch(...args),
  }
})
vi.mock('@/components/ui/messages', () => ({ notifySuccess: vi.fn(), notifyError: vi.fn() }))

const line = (amount: number, extra: Record<string, unknown> = {}) => ({
  line: {
    id: 'l1', date: '2026-12-12', amount, description: 'PIX TTRS SERVICOS', kind: 'Pix', counterpartyName: 'Ttrs Servicos', counterpartyDocument: '11222333000181', source: 'Api',
    bankVerified: true, status: 'Pending', importedByName: null, blocked: false, blockedReason: null, version: 7,
  },
  action: null, canBankEntry: false, suggestRule: false, ...extra,
}) as unknown as ReconUnpairedLine

const chart = [
  { id: 'exp', code: '3.3', name: 'Administrativas', type: 'Expense', dreGroup: 'OperatingExpenses', acceptsEntries: true, isActive: true },
  { id: 'wd', code: '5.3', name: 'Retirada de sócios', type: 'Liability', dreGroup: 'OutsideDre', acceptsEntries: true, isActive: true },
  { id: 'rev', code: '1.4', name: 'Outras receitas', type: 'Revenue', dreGroup: 'OtherResults', acceptsEntries: true, isActive: true },
]

const open = async (item: ReconUnpairedLine, over: { needsDateReason?: boolean; canCreateParty?: boolean; masked?: boolean } = {}) => {
  api.chart.mockResolvedValue(chart)
  api.centers.mockResolvedValue([])
  api.suppliers.mockResolvedValue([{ id: 'sup1', name: 'Ttrs Servicos Ltda', document: '11222333000181', defaultPaymentTermId: null }])
  api.customers.mockResolvedValue([])
  const onDone = vi.fn(async () => {})
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><LaunchDialog accountId="a1" item={item} cap={500} canApprove={false} canCreateParty={over.canCreateParty ?? true} canRemember needsDateReason={over.needsDateReason ?? false} masked={over.masked ?? false} primaryAction onDone={onDone} /></QueryClientProvider>)
  fireEvent.click(screen.getByRole('button', { name: item.line.amount < 0 ? 'Lançar despesa' : 'Lançar receita' }))
  await waitFor(() => expect(api.chart).toHaveBeenCalled())
  return onDone
}

describe('Lançar despesa e receita do extrato (BNK-05a)', () => {
  beforeEach(() => { Object.values(api).forEach((m) => m.mockReset()) })

  it('despesa: fornecedor pelo CNPJ do Pix, categoria obrigatória, Retirada de sócios fora da DRE, Lembrar manda a regra', async () => {
    const onDone = await open(line(-599.6))
    expect(await screen.findByRole('option', { name: /Ttrs Servicos Ltda/ })).toBeTruthy()
    expect(screen.queryByRole('option', { name: /Outras receitas/ })).toBeNull()
    expect(screen.queryByLabelText(/Motivo da data/)).toBeNull()
    const buttons = screen.getAllByRole('button', { name: 'Lançar despesa' })
    expect((buttons[buttons.length - 1] as HTMLButtonElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText('Categoria'), { target: { value: 'wd' } })
    expect(screen.getByText('nenhum (fora da DRE)')).toBeTruthy()
    fireEvent.click(screen.getByLabelText(/Lembrar:/))
    await waitFor(() => expect((screen.getAllByRole('button', { name: 'Lançar despesa' }).at(-1) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getAllByRole('button', { name: 'Lançar despesa' }).at(-1)!)
    await waitFor(() => expect(api.launch).toHaveBeenCalledWith('a1', 'l1', {
      partyId: 'sup1', partyName: null, accountId: 'wd', costCenterId: null, note: null, rememberRule: true, ruleKeyword: 'Ttrs Servicos Ltda', backdateReason: null, lineVersion: 7, confirmDuplicate: false,
    }))
    await waitFor(() => expect(onDone).toHaveBeenCalled())
  })

  it('receita: só categorias de receita, categoria vinda da regra e motivo da data só quando exigido', async () => {
    await open(line(1000, { launchAccountId: 'rev' }), { needsDateReason: true })
    expect(screen.queryByRole('option', { name: /Administrativas/ })).toBeNull()
    await waitFor(() => expect((screen.getByLabelText('Categoria') as HTMLSelectElement).value).toBe('rev'))
    expect(screen.getByLabelText(/Motivo da data/)).toBeTruthy()
    expect((screen.getAllByRole('button', { name: 'Lançar receita' }).at(-1) as HTMLButtonElement).disabled).toBe(true)
  })

  it('sem poder criar terceiros, o fornecedor novo bloqueia e pede para escolher da lista', async () => {
    const item = line(-10, { launchAccountId: 'exp' })
    item.line = { ...item.line, counterpartyDocument: null }
    await open(item, { canCreateParty: false })
    await waitFor(() => expect(screen.getByText(/Cadastrar fornecedor novo exige poder criar terceiros/)).toBeTruthy())
  })

  it('contraparte mascarada: não usa o nome do extrato e pede o fornecedor da lista ou o nome digitado', async () => {
    const item = line(-10)
    item.line = { ...item.line, counterpartyName: 'T*** S***', counterpartyDocument: '11.***.***/****-**' }
    await open(item, { masked: true })
    await waitFor(() => expect(screen.getByText(/mascarada para o seu perfil/)).toBeTruthy())
    expect((screen.getByLabelText(/Nome do fornecedor novo/) as HTMLInputElement).value).toBe('')
    fireEvent.change(screen.getByLabelText(/Nome do fornecedor novo/), { target: { value: 'Ttrs Servicos' } })
    await waitFor(() => expect(screen.queryByText(/mascarada para o seu perfil/)).toBeNull())
  })

  it('Lembrar exige palavra de 5 caracteres ou mais', async () => {
    const item = line(-10, { launchAccountId: 'exp' })
    item.line = { ...item.line, counterpartyName: 'Abc', counterpartyDocument: null, description: 'Pix' }
    await open(item)
    fireEvent.click(screen.getByLabelText(/Lembrar:/))
    await waitFor(() => expect(screen.getByText(/a palavra precisa ter 5 ou mais caracteres/)).toBeTruthy())
  })

  it('a palavra do Lembrar vem do fornecedor, senão da contraparte, senão da descrição, com até 60 letras', () => {
    expect(launchKeyword('Ttrs Ltda', 'Ttrs', 'PIX')).toBe('Ttrs Ltda')
    expect(launchKeyword('', 'Ttrs Servicos', 'PIX TTRS')).toBe('Ttrs Servicos')
    expect(launchKeyword('', null, 'PIX  TTRS   SERVICOS')).toBe('PIX TTRS SERVICOS')
    expect(launchKeyword('x'.repeat(80), null, '').length).toBe(60)
  })
})
