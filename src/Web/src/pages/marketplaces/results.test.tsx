import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelOrderResultDto, ChannelResultDto, ChannelResultMonthDto, ChannelResultOrderRow, ChannelResultTotals } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { EstimatedTaxForm } from './ChannelEstimatedTax'
import { MonthResultView } from './ChannelMonthResult'
import { OrderResultView } from './ChannelOrderResult'
import { ChannelResultPage } from './ChannelResultPage'
import {
  alertTarget, BEFORE_TAX, confirmedPhrase, FEES_TO_CONFIRM, defaultMode, ESTIMATED_TAX, formatPercent, INFORM_TAX, MISSING_TAX, monthPhrase, NO_COST, NO_COST_PERMISSION, NO_FINANCE, NO_SALES_MONTH,
  noCostPhrase, parsePercent, PAYOUT_PENDING, PAYOUT_PENDING_TEXT, previousPhrase, RESULT_EMPTY, RESULT_ERROR, SEE_AS_TABLE, SEE_PAYOUTS, SEE_PRODUCT, SEE_RESULT,
} from './results'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useGetChannelResult: vi.fn(),
  useListChannelResultAccounts: vi.fn(),
  useListChannelResultProducts: vi.fn(),
  useListChannelResultOrders: vi.fn(),
  saveChannelEstimatedTax: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@/components/ui/messages', async (original) => ({
  ...(await original<typeof import('@/components/ui/messages')>()),
  notifySuccess: vi.fn(),
  notifyError: vi.fn(),
}))
vi.mock('@/hooks/useMediaQuery', async (original) => ({
  ...(await original<typeof import('@/hooks/useMediaQuery')>()),
  useMediaQuery: vi.fn(() => false),
}))

const nb = (s: string | null) => s?.replace(/ /g, ' ')
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

const modules: PermissionModule[] = [{ code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions: ['view', 'edit'], hidden: false, description: 'Canais de venda.' }]
const nav: NavigationValue = { ...buildNavigation(modules, true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} }

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider><NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider></ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const totals = (over: Partial<ChannelResultTotals> = {}): ChannelResultTotals => ({
  orders: 1, units: 2, revenue: 300, returns: 0, cost: 80, margin: 220, feesExpected: 60, feesBest: 58, tax: 18, leftoverExpected: 142, leftoverBest: 144,
  pctExpected: 47.3, pctBest: 48, confirmedPercent: 62, allFinal: false, noCostOrders: 0, estimatedTaxOrders: 1, missingTaxOrders: 0, payoutPendingOrders: 0, ...over,
})
const accountRow = { accountId: 'acc-1', channel: 'test', channelName: 'Mercado Livre', name: 'Loja Teste', totals: totals(), previous: totals({ revenue: 200, leftoverBest: 100 }) }
const result = (over: Partial<ChannelResultDto> = {}): ChannelResultDto => ({
  from: '2026-12-01', to: '2026-12-09', accountId: null, canSeeCost: true, financeReleased: true, totals: totals(), previous: totals({ revenue: 200 }),
  feesByKind: [{ kind: 'Commission', label: 'Comissão', expected: 40, best: 38 }, { kind: 'Shipping', label: 'Frete', expected: 20, best: 20 }],
  weeks: [{ weekStart: '2026-11-30', revenue: 300, leftoverBest: 144 }], alerts: [], accounts: [accountRow], alertLeftoverPercent: 5, ...over,
})
const row = (over: Partial<ChannelResultOrderRow> = {}): ChannelResultOrderRow => ({
  channelOrderId: 'co-1', salesOrderId: 'so-1', accountId: 'acc-1', number: 'PV-2026-0001', date: '2026-12-08', revenue: 300, units: 2, returns: 0, cost: 80, margin: 220,
  feesExpected: 60, feesFinal: null, tax: 18, taxState: 'Estimated', leftoverExpected: 142, leftoverFinal: null, pctExpected: 47.3, pctFinal: null, stage: 'Expected',
  noCost: false, payoutPending: false, feesToConfirm: false, returnOnly: false, belowMinimum: false, noCostProductId: null, ...over,
})
const orderResult = (over: Partial<ChannelOrderResultDto> = {}): ChannelOrderResultDto => ({
  channelOrderId: 'co-1', accountId: 'acc-1', hasSale: true, canSeeCost: true, financeReleased: true, row: row(),
  feesByKind: [{ kind: 'Commission', label: 'Comissão', expected: 40, best: 40 }], estimatedTaxPercent: 6, estimatedTaxPercentAt: '2026-12-02T12:00:00Z', estimatedTaxPercentBy: 'Ana', ...over,
})

beforeEach(() => {
  vi.mocked(useMediaQuery).mockReturnValue(false)
  vi.mocked(api.useListChannelAccounts).mockReturnValue(query([{ id: 'acc-1', channel: 'test', channelName: 'Mercado Livre', name: 'Loja Teste', status: 'Connected', channelReleased: true }]))
  vi.mocked(api.useListChannelResultAccounts).mockReturnValue(query([accountRow]))
  vi.mocked(api.useListChannelResultProducts).mockReturnValue(query({ items: [], page: 1, pageSize: 25, total: 0, canSeeCost: true }))
  vi.mocked(api.useListChannelResultOrders).mockReturnValue(query({ items: [row()], page: 1, pageSize: 25, total: 1, canSeeCost: true }))
})
afterEach(() => vi.clearAllMocks())

describe('regras de texto (CA 5, 10, 14 e 19)', () => {
  it('frase do mês com e sem custo e margem', () => {
    expect(nb(monthPhrase('Mercado Livre', 1000, 250, 25, true))).toBe('Este mês no Mercado Livre: vendeu R$ 1.000,00, sobrou R$ 250,00 (25,0%)')
    expect(nb(monthPhrase('Mercado Livre', 1000, 250, 25, false))).toBe('Este mês no Mercado Livre: vendeu R$ 1.000,00')
    expect(confirmedPhrase(62)).toBe('62% já confirmado pelo repasse')
    expect(noCostPhrase(2)).toBe('2 pedidos sem custo fora da conta')
    expect(noCostPhrase(0)).toBeNull()
  })

  it('% com uma casa e "—" sem receita', () => {
    expect(formatPercent(53.3)).toBe('53,3%')
    expect(formatPercent(null)).toBe('—')
  })

  it('padrão do seletor: "Os dois" no computador; no celular, realizado quando houver', () => {
    expect(defaultMode(false, false)).toBe('Both')
    expect(defaultMode(true, true)).toBe('Final')
    expect(defaultMode(true, false)).toBe('Expected')
  })

  it('comparação com o período anterior em texto; alerta abre a visão filtrada; percentual aceita vírgula', () => {
    expect(nb(previousPhrase(300, 200))).toBe('50,0% acima do período anterior (R$ 200,00)')
    expect(alertTarget('products-low')).toEqual({ visao: 'produtos', so: 'low' })
    expect(alertTarget('orders-below-minimum')).toEqual({ visao: 'pedidos', so: 'below-minimum' })
    expect(parsePercent('6,5')).toBe(6.5)
    expect(parsePercent('')).toBeNull()
    expect(parsePercent('abc')).toBeNaN()
  })
})

describe('Resultado do canal (CA 10, 15, 19, 21 e 22)', () => {
  it('cartões, composição, gráfico com "Ver como tabela" e a visão por conta', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result()))
    await renderUi(() => <ChannelResultPage />)
    expect(screen.getByText(SEE_AS_TABLE)).not.toBeNull()
    expect(screen.getAllByText('62% já confirmado pelo repasse').length).toBeGreaterThan(0)
    expect(screen.getAllByText(/Tarifas do canal \(comissão, tarifa fixa, frete…\)/).length).toBeGreaterThan(0)
    // "Os dois": previsto e realizado lado a lado.
    expect(screen.getAllByText('R$ 142,00 (47,3%) · R$ 144,00 (48,0%)').length).toBeGreaterThan(0)
    expect(screen.getAllByText('Previsto').length).toBeGreaterThan(0)
    expect(screen.getByRole('table', { name: 'Resultado por conta' })).not.toBeNull()
  })

  it('o seletor muda a fonte dos números', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result()))
    await renderUi(() => <ChannelResultPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Previsto' }))
    expect(screen.getAllByText('R$ 142,00 (47,3%)').length).toBeGreaterThan(0)
    expect(screen.queryByText('R$ 142,00 (47,3%) · R$ 144,00 (48,0%)')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Realizado' }))
    expect(screen.getAllByText('R$ 144,00 (48,0%)').length).toBeGreaterThan(0)
  })

  it('a 400 px: cartões, realizado quando houver e a tabela do gráfico aberta', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result({ totals: totals({ allFinal: true }) })))
    await renderUi(() => <ChannelResultPage />)
    expect(screen.getByRole('button', { name: 'Realizado' }).getAttribute('aria-pressed')).toBe('true')
    expect(screen.getByRole('list', { name: 'Resultado por conta' })).not.toBeNull()
    expect(screen.queryByRole('table', { name: 'Resultado por conta' })).toBeNull()
  })

  it('sem custo e margem: só receita, com o aviso', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result({
      canSeeCost: false, totals: totals({ cost: null, margin: null, feesExpected: null, feesBest: null, tax: null, leftoverExpected: null, leftoverBest: null, pctExpected: null, pctBest: null, confirmedPercent: null }),
    })))
    await renderUi(() => <ChannelResultPage />)
    expect(screen.getByText(NO_COST_PERMISSION)).not.toBeNull()
    expect(screen.queryByText('Custo')).toBeNull()
    expect(screen.queryByText('Sobrou')).toBeNull()
  })

  it('alertas no topo (no máximo três) e sem Financeiro', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result({
      financeReleased: false,
      alerts: [
        { code: 'low_leftover', text: '12 produtos vendem com sobra abaixo de 5% neste canal', view: 'products-low', value: 900 },
        { code: 'fees_rose', text: 'As tarifas do canal subiram de 11,5% para 13,1% da venda', view: 'accounts', value: 500 },
        { code: 'below_minimum', text: 'Vendido abaixo do mínimo: 4 pedidos', view: 'orders-below-minimum', value: 100 },
        { code: 'x', text: 'quarto', view: 'accounts', value: 1 },
      ],
    })))
    await renderUi(() => <ChannelResultPage />)
    const alerts = screen.getByRole('list', { name: 'Alertas' })
    expect(within(alerts).getAllByRole('button')).toHaveLength(3)
    expect(screen.getByText(NO_FINANCE)).not.toBeNull()
  })

  it('carregando, vazio e erro', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(undefined, { isPending: true }))
    const first = await renderUi(() => <ChannelResultPage />)
    expect(first.container.querySelector('[aria-busy="true"]')).not.toBeNull()
    first.unmount()

    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result({ totals: totals({ orders: 0, revenue: 0 }) })))
    const second = await renderUi(() => <ChannelResultPage />)
    expect(screen.getByText(RESULT_EMPTY)).not.toBeNull()
    second.unmount()

    vi.mocked(api.useGetChannelResult).mockReturnValue(query(undefined, { isError: true }))
    await renderUi(() => <ChannelResultPage />)
    expect(screen.getByText(RESULT_ERROR)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Tentar de novo' })).not.toBeNull()
  })
})

describe('Quanto sobrou no pedido (CA 5, 6, 8, 9, 11 e 12)', () => {
  it('composição com o imposto estimado e a dica de quem informou', async () => {
    await renderUi(() => <OrderResultView result={orderResult()} />)
    expect(screen.getByText(ESTIMATED_TAX)).not.toBeNull()
    expect(screen.getByText('R$ 18,00')).not.toBeNull()
    expect(screen.getByText('R$ 142,00')).not.toBeNull()
    expect(screen.getByText('(47,3%)')).not.toBeNull()
  })

  it('sem imposto: "Sem imposto: falta a nota", "Antes do imposto" e "Informar o imposto estimado"; nunca zero', async () => {
    await renderUi(() => <OrderResultView result={orderResult({ row: row({ tax: null, taxState: 'Missing', leftoverExpected: 160, pctExpected: 53.3 }) })} />)
    expect(screen.getAllByText(MISSING_TAX).length).toBeGreaterThan(0)
    expect(screen.getByText(BEFORE_TAX)).not.toBeNull()
    expect(screen.getByRole('link', { name: INFORM_TAX })).not.toBeNull()
    expect(screen.queryByText('R$ 0,00')).toBeNull()
  })

  it('previsto e realizado lado a lado, com a diferença; repasse ainda não conferido', async () => {
    await renderUi(() => <OrderResultView result={orderResult({ row: row({ stage: 'Final', feesFinal: 58, leftoverFinal: 144, pctFinal: 48 }) })} />)
    expect(screen.getByText('Realizado', { selector: 'th' })).not.toBeNull()
    expect(screen.getByText('R$ 2,00')).not.toBeNull()

    await renderUi(() => <OrderResultView result={orderResult({ row: row({ payoutPending: true }) })} />)
    expect(screen.getByText(PAYOUT_PENDING)).not.toBeNull()
    expect(screen.getByText(PAYOUT_PENDING_TEXT)).not.toBeNull()
    expect(screen.getByText(SEE_PAYOUTS)).not.toBeNull()
  })

  it('sem custo: "Sem custo" e "Ver o produto"; sem permissão: o aviso', async () => {
    await renderUi(() => <OrderResultView result={orderResult({ row: row({ noCost: true, cost: null, margin: null, leftoverExpected: null, pctExpected: null, noCostProductId: 'p-1' }) })} />)
    expect(screen.getAllByText(NO_COST).length).toBeGreaterThan(0)
    expect(screen.getByRole('link', { name: SEE_PRODUCT })).not.toBeNull()

    await renderUi(() => <OrderResultView result={orderResult({ canSeeCost: false, row: null })} />)
    expect(screen.getByText(NO_COST_PERMISSION)).not.toBeNull()
  })
})

describe('frase do mês na visão geral (CA 14 e 19)', () => {
  const month = (over: Partial<ChannelResultMonthDto> = {}): ChannelResultMonthDto => ({ from: '2026-12-01', to: '2026-12-09', canSeeCost: true, financeReleased: true, accounts: [accountRow], ...over })

  it('vendeu, sobrou, Previsto, confirmado e "Ver o resultado"', async () => {
    await renderUi(() => <MonthResultView month={month()} />)
    expect(screen.getByText(/Este mês no Mercado Livre: vendeu R\$ 300,00, sobrou R\$ 144,00 \(48,0%\)/)).not.toBeNull()
    expect(screen.getByText('Previsto')).not.toBeNull()
    expect(screen.getByText('62% já confirmado pelo repasse')).not.toBeNull()
    expect(screen.getByRole('link', { name: SEE_RESULT })).not.toBeNull()
  })

  it('sem custo e margem: só vendeu; sem vendas: "Ainda não há vendas neste mês"', async () => {
    await renderUi(() => <MonthResultView month={month({ canSeeCost: false, accounts: [{ ...accountRow, totals: totals({ leftoverBest: null, pctBest: null }) }] })} />)
    expect(screen.getByText('Este mês no Mercado Livre: vendeu R$ 300,00')).not.toBeNull()
    expect(screen.queryByText(/sobrou/)).toBeNull()

    await renderUi(() => <MonthResultView month={month({ accounts: [{ ...accountRow, totals: totals({ orders: 0, revenue: 0 }) }] })} />)
    expect(screen.getByText(new RegExp(NO_SALES_MONTH))).not.toBeNull()
  })
})

describe('revisão de segurança: fora da conta (M1 e M2)', () => {
  it('composição mostra a receita na conta e o que ficou de fora; tarifas a confirmar no topo', async () => {
    vi.mocked(api.useGetChannelResult).mockReturnValue(query(result({
      totals: totals({ revenue: 750, composedRevenue: 300, noCostRevenue: 150, noCostOrders: 1, feesToConfirmOrders: 1, feesToConfirmRevenue: 300 }),
    })))
    await renderUi(() => <ChannelResultPage />)
    expect(screen.getAllByText((_, el) => !!el && el.children.length === 0 && !!nb(el.textContent)?.includes('dos quais R$ 150,00 sem custo e R$ 300,00 com tarifas a confirmar, fora da conta')).length).toBeGreaterThan(0)
    expect(screen.getByText('1 pedido com tarifas a confirmar, fora da sobra')).not.toBeNull()
    expect(screen.getByText('1 pedido sem custo fora da conta')).not.toBeNull()
  })

  it('frase do mês leva os chips "Sem custo", "Antes do imposto" e "Tarifas a confirmar"', async () => {
    const t = totals({ noCostOrders: 1, missingTaxOrders: 1, feesToConfirmOrders: 1, noCostRevenue: 100 })
    await renderUi(() => <MonthResultView month={{ from: '2026-12-01', to: '2026-12-09', canSeeCost: true, financeReleased: true, accounts: [{ ...accountRow, totals: t }] }} />)
    expect(screen.getByText(NO_COST)).not.toBeNull()
    expect(screen.getByText(BEFORE_TAX)).not.toBeNull()
    expect(screen.getByText(FEES_TO_CONFIRM)).not.toBeNull()
  })

  it('pedido com tarifas a confirmar: chip e sobra "—"', async () => {
    await renderUi(() => <OrderResultView result={orderResult({ row: row({ feesToConfirm: true, feesExpected: null, leftoverExpected: null, pctExpected: null }) })} />)
    expect(screen.getAllByText(FEES_TO_CONFIRM).length).toBeGreaterThan(0)
    expect(screen.queryByText('R$ 142,00')).toBeNull()
  })
})

describe('Imposto estimado sobre a venda (CA 11)', () => {
  it('recusa fora do teto antes de enviar e salva com a versão', async () => {
    vi.mocked(api.saveChannelEstimatedTax).mockResolvedValue({} as never)
    await renderUi(() => <EstimatedTaxForm tax={{ accountId: 'acc-1', percent: null, at: null, by: null, max: 40, canEdit: true, version: 3 }} />)
    const field = screen.getByLabelText(/Percentual/)
    fireEvent.change(field, { target: { value: '55' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar imposto estimado' }))
    expect(await screen.findByText(/de 0 a 40/)).not.toBeNull()
    expect(api.saveChannelEstimatedTax).not.toHaveBeenCalled()
    fireEvent.change(field, { target: { value: '6,5' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar imposto estimado' }))
    await waitFor(() => expect(api.saveChannelEstimatedTax).toHaveBeenCalledWith('acc-1', { percent: 6.5, version: 3 }))
  })

  it('sem poder editar: só leitura, com quem informou', async () => {
    await renderUi(() => <EstimatedTaxForm tax={{ accountId: 'acc-1', percent: 6, at: '2026-12-02T12:00:00Z', by: 'Ana', max: 40, canEdit: false, version: 3 }} />)
    expect(screen.queryByRole('button', { name: 'Salvar imposto estimado' })).toBeNull()
    expect(screen.getByText(/^Percentual informado em 02.12.2026 por Ana. Mudar o percentual muda também/)).not.toBeNull()
  })
})
