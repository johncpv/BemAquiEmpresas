import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { RedemptionDialog } from './RedemptionDialog'

const api = vi.hoisted(() => ({ redeem: vi.fn(), banks: vi.fn(), chart: vi.fn() }))
vi.mock('@/api/generated/bemaqui', async () => {
  const { useQuery } = await import('@tanstack/react-query')
  return {
    useListBankAccounts: () => useQuery({ queryKey: ['banks'], queryFn: () => api.banks() }),
    useListAccounts: () => useQuery({ queryKey: ['chart'], queryFn: () => api.chart() }),
    getListBankAccountsQueryKey: () => ['banks'],
    createRedemptionFromLine: (...args: unknown[]) => api.redeem(...args),
  }
})
vi.mock('@/components/ui/messages', () => ({ notifySuccess: vi.fn(), notifyError: vi.fn() }))

const item = {
  line: {
    id: 'l1', date: '2026-12-14', amount: 400.8, description: 'Cdb Credito Banco Inter S A', kind: 'Yield', counterpartyName: null, counterpartyDocument: null, source: 'Api',
    bankVerified: true, status: 'Pending', importedByName: null, blocked: false, blockedReason: null, version: 3,
  },
  action: { kind: 'BankEntry', text: 'Lançar como Rendimento sem OP', entryKind: 'Yield', accountId: 'rev-13', accountName: 'Receitas financeiras' },
  canBankEntry: true, suggestRule: false,
} as unknown as ReconUnpairedLine

const chart = [{ id: 'rev-13', code: '1.3', name: 'Receitas financeiras', type: 'Revenue', acceptsEntries: true, isActive: true }]

const open = async (investments: { id: string; name: string }[], canCreate = true) => {
  api.banks.mockResolvedValue({ items: investments.map((a) => ({ ...a, kind: 'Investment', isActive: true })) })
  api.chart.mockResolvedValue(chart)
  const onDone = vi.fn(async () => {})
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><RedemptionDialog accountId="a1" accountName="Inter" item={item} cap={500} canApprove={false} canCreate={canCreate} onDone={onDone} /></QueryClientProvider>)
  fireEvent.click(screen.getByRole('button', { name: 'Resgate de aplicação' }))
  await waitFor(() => expect(api.banks).toHaveBeenCalled())
  return onDone
}

const confirm = () => screen.getByRole('button', { name: 'Conciliar o resgate' }) as HTMLButtonElement

describe('Resgate de aplicação (BNK-05b)', () => {
  beforeEach(() => { api.redeem.mockReset(); api.banks.mockReset(); api.chart.mockReset() })

  it('vem com tudo como valor aplicado e a conta de aplicação; o rendimento informado tira do aplicado e vai para a receita financeira', async () => {
    const onDone = await open([{ id: 'inv1', name: 'CDB Inter' }])
    expect(screen.getByText(/Resgate de aplicação não é receita/)).toBeTruthy()
    expect(await screen.findByRole('option', { name: 'CDB Inter' })).toBeTruthy()
    fireEvent.change(screen.getByLabelText(/^Rendimento/), { target: { value: '0,80' } })
    expect((screen.getByLabelText(/^Valor aplicado que voltou/) as HTMLInputElement).value).toBe('400,00')
    await waitFor(() => expect(confirm().disabled).toBe(false))
    fireEvent.click(confirm())
    await waitFor(() => expect(api.redeem).toHaveBeenCalledWith('a1', 'l1', {
      fromAccountId: 'inv1', newAccountName: null, principal: 400, yield: 0.8, yieldAccountId: 'rev-13', reason: null, backdateReason: null, lineVersion: 3,
    }))
    await waitFor(() => expect(onDone).toHaveBeenCalled())
  })

  it('soma que não bate não deixa confirmar', async () => {
    await open([{ id: 'inv1', name: 'CDB Inter' }])
    await screen.findByRole('option', { name: 'CDB Inter' })
    fireEvent.change(screen.getByLabelText(/^Valor aplicado que voltou/), { target: { value: '300,00' } })
    expect(screen.getByText(/precisa ser o valor da linha/)).toBeTruthy()
    expect(confirm().disabled).toBe(true)
  })

  it('sem conta de aplicação, oferece criar "Conta de aplicação Inter" e só confirma depois de marcar', async () => {
    await open([])
    await waitFor(() => expect(screen.getByLabelText('Nome da conta nova')).toBeTruthy())
    expect((screen.getByLabelText('Nome da conta nova') as HTMLInputElement).value).toBe('Conta de aplicação Inter')
    expect(confirm().disabled).toBe(true)
    fireEvent.click(screen.getByLabelText(/Criar a conta “Conta de aplicação Inter”/))
    await waitFor(() => expect(confirm().disabled).toBe(false))
    fireEvent.click(confirm())
    await waitFor(() => expect(api.redeem).toHaveBeenCalledWith('a1', 'l1', expect.objectContaining({ fromAccountId: null, newAccountName: 'Conta de aplicação Inter', principal: 400.8, yield: 0 })))
  })
})
