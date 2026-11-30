import { fireEvent, render, screen, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { describe, expect, it, vi } from 'vitest'
import type { MrrMonthView, RecurringRevenueView } from '@/api/generated/model'
import { RecurringRevenuePage } from './RecurringRevenuePage'
import { compositionRows, seriesSummary } from './recurring-revenue'

const state = vi.hoisted(() => ({ query: {} as Record<string, unknown>, mobile: false }))

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetRecurringRevenue: () => state.query,
}))
vi.mock('@/hooks/useMediaQuery', async (original) => ({
  ...(await original<typeof import('@/hooks/useMediaQuery')>()),
  useMediaQuery: () => state.mobile,
}))
vi.mock('@/shell/PageHeading', () => ({ PageHeading: ({ title, actions }: { title: string; actions?: ReactNode }) => <header><h1>{title}</h1>{actions}</header> }))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ to, children, className }: { to: string; children: ReactNode; className?: string }) => <a href={to} className={className}>{children}</a>,
}))
vi.mock('recharts', async (original) => ({
  ...(await original<typeof import('recharts')>()),
  ResponsiveContainer: ({ children }: { children: ReactNode }) => <div style={{ width: 600, height: 260 }}>{children}</div>,
}))

const month = (competence: string, mrr: number, extra: Partial<MrrMonthView> = {}): MrrMonthView => ({
  competence, mrr, activeCount: 2, new: 0, expansion: 0, contraction: 0, churn: 0, paused: 0, reactivation: 0, churnPct: null, ...extra,
})

const empty: RecurringRevenueView = {
  hasSubscriptions: false, competence: '2026-11-01', series: [], byPlan: [], upcoming: [], rows: [], page: 1, pageSize: 20, total: 0, totalMrr: 0, plans: [], canSeeOverdue: false,
  updatedAt: '2026-11-30T12:00:00Z',
  cards: {
    mrr: 0, arr: 0, activeCount: 0, averageTicket: 0, newCount: 0, newMrr: 0, expansionMrr: 0, contractionMrr: 0, churnCount: 0, churnMrr: 0, churnPct: null, reactivationMrr: 0,
    pausedMrr: 0, netNewMrr: 0, previousMrr: 0, suspendedCount: 0, suspendedMrr: 0, startingCount: 0, startingMrr: 0, overdueCount: null, overdueBalance: null, delinquencyPct: null,
  },
}

const full: RecurringRevenueView = {
  ...empty, hasSubscriptions: true, canSeeOverdue: true, total: 2, totalMrr: 800, plans: ['Plano A', 'Plano B'],
  cards: { ...empty.cards, mrr: 800, arr: 9_600, activeCount: 2, averageTicket: 400, newCount: 1, newMrr: 300, churnCount: 1, churnMrr: 200, churnPct: 28.6, netNewMrr: 100, previousMrr: 700, overdueCount: 1, overdueBalance: 500, delinquencyPct: 62.5 },
  series: [month('2026-10-01', 700), month('2026-11-01', 800, { new: 300, churn: 200, churnPct: 28.6 })],
  byPlan: [{ planName: 'Plano A', activeCount: 1, mrr: 500 }, { planName: 'Plano B', activeCount: 1, mrr: 300 }],
  upcoming: [{ kind: 'Adjustment', date: '2026-12-10', subscriptionId: 's1', contractId: 'c1', customerName: 'Acme', planName: 'Plano A', amount: 520, detail: 'Reajuste anual a confirmar.', actionLabel: 'Confirmar reajuste', url: '/app/contratos/c1?aba=assinatura' }],
  rows: [
    { subscriptionId: 's1', contractId: 'c1', partyId: 'p1', customerName: 'Acme', planName: 'Plano A', monthlyAmount: 500, mrr: 500, startedOn: '2026-08-10', fidelityEndsOn: '2027-08-10', endsOn: null, situation: 'Active', nextCompetence: '2026-12-01', overdueCount: 1, overdueBalance: 500 },
    { subscriptionId: 's2', contractId: 'c2', partyId: 'p2', customerName: 'Beta', planName: 'Plano B', monthlyAmount: 300, mrr: 300, startedOn: '2026-11-05', fidelityEndsOn: null, endsOn: null, situation: 'Active', nextCompetence: '2026-12-01', overdueCount: 0, overdueBalance: 0 },
  ],
}

const ready = (data: RecurringRevenueView) => { state.query = { data, isPending: false, isError: false, refetch: vi.fn() } }

describe('Receita recorrente (REC-01f)', () => {
  it('tenant sem assinatura (Konebras): estado vazio com a ação para começar, sem número nem exportação', () => {
    ready(empty)
    render(<RecurringRevenuePage />)
    expect(screen.getByText('Nenhuma assinatura ainda.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Criar o primeiro plano' }).getAttribute('href')).toBe('/app/estoque/itens/novo')
    expect(screen.queryByText('Exportar CSV')).toBeNull()
    expect(screen.queryByText(/MRR de/)).toBeNull()
  })

  it('carregando e erro: esqueleto e o que fazer', () => {
    state.query = { data: undefined, isPending: true, isError: false, refetch: vi.fn() }
    const { unmount } = render(<RecurringRevenuePage />)
    expect(screen.getByLabelText('Carregando a receita recorrente')).toBeTruthy()
    unmount()
    state.query = { data: undefined, isPending: false, isError: true, refetch: vi.fn() }
    render(<RecurringRevenuePage />)
    expect(screen.getByRole('alert').textContent).toContain('Não foi possível montar a receita recorrente.')
    expect(screen.getByRole('button', { name: 'Tentar de novo' })).toBeTruthy()
  })

  it('cartões, total que fecha com o MRR, ação de cada próxima e a tabela alternativa ao gráfico', () => {
    ready(full)
    state.mobile = false
    render(<RecurringRevenuePage />)
    const cards = screen.getByRole('region', { name: 'Indicadores' })
    expect(within(cards).getByText('MRR de nov/26')).toBeTruthy()
    expect(cards.textContent).toContain('R$ 800,00')
    expect(cards.textContent).toContain('churn 28,6%')
    expect(cards.textContent).toContain('inadimplência 62,5%')
    expect(screen.getByText(/Total do filtro \(2\)/).closest('tr')!.textContent).toContain('R$ 800,00')
    expect(screen.getByRole('link', { name: 'Confirmar reajuste' }).getAttribute('href')).toBe('/app/contratos/c1?aba=assinatura')
    expect(screen.getByRole('button', { name: 'Ver como tabela' }).getAttribute('aria-expanded')).toBe('false')
    expect(screen.getByText('Exportar CSV')).toBeTruthy()
  })

  it('celular: a tabela do gráfico vem aberta e as assinaturas viram cartões', () => {
    ready(full)
    state.mobile = true
    render(<RecurringRevenuePage />)
    expect(screen.getByRole('button', { name: 'Ocultar a tabela' }).getAttribute('aria-expanded')).toBe('true')
    expect(screen.queryByText(/Total do filtro/)).toBeNull()
    expect(screen.getAllByRole('link', { name: 'Abrir assinatura' })).toHaveLength(2)
    fireEvent.click(screen.getByRole('button', { name: 'Acme' }))
    expect(screen.getByRole('button', { name: /Limpar o filtro de cliente/ }).textContent).toContain('Acme')
    state.mobile = false
  })

  it('sem acesso ao Financeiro: o atraso fica de fora com a explicação', () => {
    ready({ ...full, canSeeOverdue: false, cards: { ...full.cards, overdueCount: null, overdueBalance: null, delinquencyPct: null } })
    render(<RecurringRevenuePage />)
    expect(screen.getByText(/sem acesso a ele, o atraso não aparece/)).toBeTruthy()
    expect(screen.queryByRole('columnheader', { name: 'Em atraso' })).toBeNull()
  })

  it('composição: entradas positivas e saídas negativas; resumo com a variação', () => {
    const rows = compositionRows([month('2026-11-01', 800, { new: 300, reactivation: 50, expansion: 20, contraction: 10, churn: 200, paused: 40 })])
    expect(rows[0]).toEqual({ mes: 'nov/26', novo: 350, expansao: 20, contracao: -10, perdido: -240 })
    expect(seriesSummary(full.series, (v) => `R$ ${v}`)).toBe('O MRR foi de R$ 700 em out/26 para R$ 800 em nov/26 (+14,3%).')
  })
})
