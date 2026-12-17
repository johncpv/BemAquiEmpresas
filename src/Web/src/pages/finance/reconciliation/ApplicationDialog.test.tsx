import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { ApplicationDialog } from './ApplicationDialog'

const api = vi.hoisted(() => ({ apply: vi.fn(), banks: vi.fn() }))
vi.mock('@/api/generated/bemaqui', async () => {
  const { useQuery } = await import('@tanstack/react-query')
  return {
    useListBankAccounts: () => useQuery({ queryKey: ['banks'], queryFn: () => api.banks() }),
    getListBankAccountsQueryKey: () => ['banks'],
    getGetBankBalancesQueryKey: () => ['balances'],
    createApplicationFromLine: (...args: unknown[]) => api.apply(...args),
  }
})
vi.mock('@/components/ui/messages', () => ({ notifySuccess: vi.fn(), notifyError: vi.fn() }))

const item = {
  line: {
    id: 'l1', date: '2026-12-12', amount: -1000, description: 'APLICACAO CDB', kind: 'Other', counterpartyName: null, counterpartyDocument: null, source: 'Api',
    bankVerified: true, status: 'Pending', importedByName: null, blocked: false, blockedReason: null, version: 5,
  },
  action: null, canBankEntry: false, suggestRule: false,
} as unknown as ReconUnpairedLine

const open = async (investments: { id: string; name: string }[], canCreate = true) => {
  api.banks.mockResolvedValue({ items: investments.map((a) => ({ id: a.id, name: a.name, kind: 'Investment', isActive: true })) })
  const onDone = vi.fn(async () => {})
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><ApplicationDialog accountId="a1" accountName="Inter" item={item} cap={500} canApprove={false} canCreate={canCreate} needsDateReason={false} onDone={onDone} /></QueryClientProvider>)
  fireEvent.click(screen.getByRole('button', { name: 'Aplicação financeira' }))
  await waitFor(() => expect(api.banks).toHaveBeenCalled())
  return onDone
}

const confirm = () => screen.getByRole('button', { name: 'Conciliar a aplicação' }) as HTMLButtonElement

describe('Aplicação financeira (BNK-05c)', () => {
  beforeEach(() => { api.apply.mockReset(); api.banks.mockReset() })

  it('vem com o valor da linha e a conta de aplicação; confirma como transferência', async () => {
    const onDone = await open([{ id: 'inv1', name: 'CDB Inter' }])
    expect(screen.getByText(/Aplicação financeira não é despesa/)).toBeTruthy()
    expect(await screen.findByRole('option', { name: 'CDB Inter' })).toBeTruthy()
    expect((screen.getByLabelText(/^Valor aplicado/) as HTMLInputElement).value).toBe('1.000,00')
    await waitFor(() => expect(confirm().disabled).toBe(false))
    fireEvent.click(confirm())
    await waitFor(() => expect(api.apply).toHaveBeenCalledWith('a1', 'l1', { toAccountId: 'inv1', newAccountName: null, amount: 1000, backdateReason: null, lineVersion: 5, openingBalance: null, confirmDuplicate: false }))
    await waitFor(() => expect(onDone).toHaveBeenCalled())
  })

  it('valor diferente da linha não deixa confirmar', async () => {
    await open([{ id: 'inv1', name: 'CDB Inter' }])
    await screen.findByRole('option', { name: 'CDB Inter' })
    fireEvent.change(screen.getByLabelText(/^Valor aplicado/), { target: { value: '900,00' } })
    expect(screen.getByText(/precisa ser o valor da linha/)).toBeTruthy()
    expect(confirm().disabled).toBe(true)
  })

  it('sem conta de aplicação, oferece criar com saldo inicial zero e só confirma depois de marcar', async () => {
    await open([])
    await waitFor(() => expect(screen.getByLabelText('Nome da conta nova')).toBeTruthy())
    expect((screen.getByLabelText('Nome da conta nova') as HTMLInputElement).value).toBe('Conta de aplicação Inter')
    expect((screen.getByLabelText(/^Quanto já estava aplicado/) as HTMLInputElement).value).toBe('0,00')
    expect(screen.getByText(/a conta fica com R\$\s1.000,00 depois desta aplicação/)).toBeTruthy()
    expect(screen.queryByLabelText(/Motivo da data/)).toBeNull()
    expect(confirm().disabled).toBe(true)
    fireEvent.click(screen.getByLabelText(/Criar a conta “Conta de aplicação Inter”/))
    await waitFor(() => expect(confirm().disabled).toBe(false))
    fireEvent.click(confirm())
    await waitFor(() => expect(api.apply).toHaveBeenCalledWith('a1', 'l1', expect.objectContaining({ toAccountId: null, newAccountName: 'Conta de aplicação Inter', amount: 1000, openingBalance: 0 })))
  })
})
