import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelFeeAccountsDto, ChannelOrderFeesDto } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { FeeAccountsForm } from './ChannelFeeAccounts'
import { ChannelOrderFees, FeesView } from './ChannelOrderFees'
import { chooseAccount, FEES_EMPTY, FEES_ERROR, FEES_TO_CONFIRM, FORECAST, MARK_CONFIRMED, NEXT_STEP_MARGIN, PAYOUT_OVERDUE, PAYOUT_TO_CONFIRM, TO_CONFIRM_WITH_ACCOUNTANT } from './fees'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelOrderFees: vi.fn(),
  refreshChannelOrderFees: vi.fn(),
  saveChannelFeeAccounts: vi.fn(),
  confirmChannelFeeAccounts: vi.fn(),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
  notifyError: vi.fn(),
}))

afterEach(() => vi.clearAllMocks())

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider>{ui()}</ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const fees = (over: Partial<ChannelOrderFeesDto> = {}): ChannelOrderFeesDto => ({
  orderId: 'o-1', feesState: 'Informed', stage: 'Expected', total: 60, gross: 300, net: 240, expectedPayoutDate: '2026-12-18', payoutDateToConfirm: false,
  imported: true, paidInChannel: true, canRefresh: true, canSeeReceivable: true, financePendings: [],
  fees: [
    { kind: 'Commission', label: 'Comissão', amount: 36, direction: 'Charge', stage: 'Expected', source: 'OrderResource', sourceLabel: 'Pedido' },
    { kind: 'Adjustment', label: 'Ajustes', amount: 2.5, direction: 'Credit', stage: 'Expected', source: 'OrderResource', sourceLabel: 'Pedido' },
  ],
  receivable: { id: 'r-1', number: 'CR-2026-0001', status: 'Open', gross: 300, expectedFee: 60, net: 240, balance: 240, dueDate: '2026-12-18', hasSettlement: false, payoutOverdue: false },
  ...over,
})

describe('Tarifas do canal no pedido (CA 22)', () => {
  it('mostra as tarifas com a faixa Previsto, o líquido, o título e o próximo passo', async () => {
    await renderUi(() => <FeesView fees={fees()} />)
    expect(screen.getByText(FORECAST)).not.toBeNull()
    expect(screen.getAllByText('Comissão').length).toBeGreaterThan(0)
    expect(screen.getAllByText(/informada pelo canal no pedido/).length).toBeGreaterThan(0)
    expect(screen.getByText('CR-2026-0001')).not.toBeNull()
    expect(screen.getByText(NEXT_STEP_MARGIN)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Atualizar tarifas' })).not.toBeNull()
  })

  it('sem tarifas: vazio, "Tarifas a confirmar" e "Data do repasse a confirmar"', async () => {
    await renderUi(() => <FeesView fees={fees({ feesState: 'ToConfirm', fees: [], total: 0, payoutDateToConfirm: true })} />)
    expect(screen.getByText(FEES_EMPTY)).not.toBeNull()
    expect(screen.getByText(FEES_TO_CONFIRM)).not.toBeNull()
    expect(screen.getByText(PAYOUT_TO_CONFIRM)).not.toBeNull()
  })

  it('sem finance.view o título não aparece; sem marketplaces.edit não há "Atualizar tarifas"', async () => {
    await renderUi(() => <FeesView fees={fees({ canSeeReceivable: false, receivable: null, canRefresh: false })} />)
    expect(screen.queryByText('CR-2026-0001')).toBeNull()
    expect(screen.queryByRole('region', { name: 'Financeiro' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Atualizar tarifas' })).toBeNull()
    expect(screen.getAllByText(/240,00/).length).toBeGreaterThan(0)
  })

  it('repasse vencido aparece como "Repasse atrasado"', async () => {
    await renderUi(() => <FeesView fees={fees({ receivable: { ...fees().receivable!, payoutOverdue: true } })} />)
    expect(screen.getAllByText(PAYOUT_OVERDUE).length).toBeGreaterThan(0)
  })

  it('"Atualizar tarifas" só pede ao canal', async () => {
    vi.mocked(api.refreshChannelOrderFees).mockResolvedValue({ orderId: 'o-1', queued: true })
    await renderUi(() => <FeesView fees={fees()} />)
    fireEvent.click(screen.getByRole('button', { name: 'Atualizar tarifas' }))
    await waitFor(() => expect(api.refreshChannelOrderFees).toHaveBeenCalledWith('o-1'))
  })

  it('erro isolado com "Tentar de novo"', async () => {
    const refetch = vi.fn()
    vi.mocked(api.useGetChannelOrderFees).mockReturnValue({ isPending: false, isError: true, data: undefined, refetch } as never)
    await renderUi(() => <ChannelOrderFees channelOrderId="o-1" />)
    expect(screen.getByText(FEES_ERROR)).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))
    expect(refetch).toHaveBeenCalled()
  })
})

const accounts = (over: Partial<ChannelFeeAccountsDto> = {}): ChannelFeeAccountsDto => ({
  accountId: 'acc-1', allConfirmed: false, payoutDaysAfterDelivery: null, costCenterId: null, costCenterName: null, canEdit: true,
  options: [{ id: 'l-1', code: '4.1', name: 'Comissões de marketplace' }], costCenters: [],
  rows: [
    { kind: 'Commission', label: 'Comissão', ledgerAccountId: null, ledgerAccountName: null, suggestedAccountId: 'l-1', suggestedAccountName: 'Comissões de marketplace', confirmed: false, confirmedAt: null },
    { kind: 'FixedFee', label: 'Tarifa fixa', ledgerAccountId: 'l-1', ledgerAccountName: 'Comissões de marketplace', suggestedAccountId: 'l-1', suggestedAccountName: 'Comissões de marketplace', confirmed: false, confirmedAt: null },
  ],
  ...over,
})

describe('Onde lançar cada tarifa (CA 19 e 20)', () => {
  it('linha sem conta em âmbar, selo da contadora e "Marcar como confirmado" só com todas', async () => {
    await renderUi(() => <FeeAccountsForm data={accounts()} editable mobile={false} />)
    expect(screen.getByText(chooseAccount('Comissão'))).not.toBeNull()
    expect(screen.getByText(TO_CONFIRM_WITH_ACCOUNTANT)).not.toBeNull()
    expect((screen.getByRole('button', { name: MARK_CONFIRMED }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('a sugerida só vale depois de salva', async () => {
    vi.mocked(api.saveChannelFeeAccounts).mockResolvedValue(accounts())
    await renderUi(() => <FeeAccountsForm data={accounts()} editable mobile={false} />)
    fireEvent.click(screen.getByRole('button', { name: 'Usar a sugerida' }))
    fireEvent.click(screen.getByRole('button', { name: 'Salvar onde lançar' }))
    await waitFor(() => expect(api.saveChannelFeeAccounts).toHaveBeenCalledWith('acc-1', {
      rows: [{ kind: 'Commission', ledgerAccountId: 'l-1' }, { kind: 'FixedFee', ledgerAccountId: 'l-1' }], payoutDaysAfterDelivery: null, costCenterId: null,
    }))
  })

  it('no celular fica só para leitura', async () => {
    const view = await renderUi(() => <FeeAccountsForm data={accounts()} editable={false} mobile />)
    expect(within(view.container).queryByRole('combobox')).toBeNull()
    expect(screen.queryByRole('button', { name: MARK_CONFIRMED })).toBeNull()
    expect(screen.getByText(/só para leitura/)).not.toBeNull()
  })
})
