import { screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ContractResultView, ResultRevenue } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { marginAlert, resultRows } from './contract-result'
import { ContractResultTab } from './ContractResultTab'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetContractResult: vi.fn(),
}))

const rev = (contracted: number, billed = 0, received = 0, overdue = 0): ResultRevenue => ({ contracted, billed, received, receivable: billed - received, overdue })

const view = (over: Partial<ContractResultView> = {}): ContractResultView => ({
  contractId: 'k1', number: 'CTR-2026-0001', projectId: 'p1', projectNumber: 'PRJ-2026-0001', executionKind: 'Fabrication', subscriptions: 0, titles: 2,
  milestones: rev(110_000, 80_000, 60_000, 20_000), subscriptionRevenue: rev(0), total: rev(110_000, 80_000, 60_000, 20_000), cost: null, mrr: null,
  updatedAt: '2026-11-30T12:00:00Z', ...over,
})

const cost = (deviationPp: number, current = 47_000): ContractResultView['cost'] => ({
  budgeted: 60_000, realized: 55_000, projected: 65_000, noCostBudget: false, hasProject: true, lines: [],
  margin: { planned: 52_000, plannedPct: 46.4286, current, currentPct: 41.9643, deviationPp },
})

const mock = (data: ContractResultView) => vi.mocked(api.useGetContractResult).mockReturnValue({ data, isPending: false, isError: false } as never)

describe('resultado do contrato (EXE-07)', () => {
  afterEach(() => vi.clearAllMocks())

  it('linhas por origem: só Marcos sem assinatura; com assinatura, Assinatura e Total', () => {
    expect(resultRows(view()).map((r) => r.key)).toEqual(['milestones'])
    expect(resultRows(view({ subscriptions: 1, subscriptionRevenue: rev(2_000) })).map((r) => r.key)).toEqual(['milestones', 'subscription', 'total'])
  })

  it('sem a permissão de assinatura: sem a linha Assinatura, com o Total e o aviso', async () => {
    const limited = view({ subscriptions: 1, subscriptionRevenue: null, total: rev(112_000, 82_000, 61_000, 21_000) })
    expect(resultRows(limited).map((r) => r.key)).toEqual(['milestones', 'total'])
    mock(limited)
    renderWithRouter(() => <ContractResultTab contractId="k1" partyId="c1" />)
    expect(await screen.findByText(/Assinatura: sem acesso/)).toBeTruthy()
    expect(screen.queryByRole('rowheader', { name: 'Assinatura' })).toBeNull()
  })

  it('alerta da margem: abaixo da prevista é alerta, prejuízo é crítico, sem custo nada', () => {
    expect(marginAlert(view())).toBeNull()
    expect(marginAlert(view({ cost: cost(-4.46) }))).toBe('warn')
    expect(marginAlert(view({ cost: cost(-60, -5_000) }))).toBe('crit')
    expect(marginAlert(view({ cost: cost(1.2) }))).toBeNull()
  })

  it('sem a permissão de custo, não mostra custo e avisa; vencido leva a cobrar', async () => {
    mock(view())
    renderWithRouter(() => <ContractResultTab contractId="k1" partyId="c1" />)
    expect(await screen.findByText('Custo e margem exigem a permissão de ver custo.')).toBeTruthy()
    expect(screen.queryByText('Margem atual')).toBeNull()
    expect(screen.getByRole('link', { name: /cobrar/ })).toBeTruthy()
    expect(screen.queryByText('MRR do contrato')).toBeNull()
  })

  it('com custo e assinatura: margem com o alerta, link para os custos e MRR', async () => {
    mock(view({ cost: cost(-4.4643), subscriptions: 1, subscriptionRevenue: rev(2_000, 2_000, 1_000), mrr: { competence: '2026-11-01', mrr: 1_000, arr: 12_000 } }))
    renderWithRouter(() => <ContractResultTab contractId="k1" partyId="c1" />)
    expect(await screen.findByText('Margem atual')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver custos do projeto' })).toBeTruthy()
    expect(screen.getByText('MRR do contrato')).toBeTruthy()
    expect(screen.getByRole('rowheader', { name: 'Total' })).toBeTruthy()
  })

  it('sem título emitido: estado vazio com o próximo passo', async () => {
    mock(view({ titles: 0, milestones: rev(110_000), total: rev(110_000) }))
    renderWithRouter(() => <ContractResultTab contractId="k1" partyId="c1" />)
    expect(await screen.findByText('Nenhum título emitido ainda.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver marcos' })).toBeTruthy()
  })
})
