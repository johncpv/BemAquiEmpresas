import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { PayoutDetailDto, PayoutListRow, PayoutOverviewDto, PayoutWeekRow } from '@/api/generated/model'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { PayoutDetail } from './ChannelPayoutPage'
import { ChannelPayoutsPage, PayoutCard, WeekCard } from './ChannelPayoutsPage'
import {
  coveragePhrase, DESKTOP_ONLY, FORECAST_TAB, NO_STATEMENT, NOT_READY, PAYOUTS_EMPTY, PAYOUTS_ERROR, PAYOUTS_TAB, SEND_FILE, signedMoney, situationLook, uploadedSeal, weekLabel,
} from './payouts'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelPayoutOverview: vi.fn(),
  useListChannelPayoutWeeks: vi.fn(),
  useListChannelPayouts: vi.fn(),
  useListChannelPayoutForecast: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@/hooks/useMediaQuery', async (original) => ({
  ...(await original<typeof import('@/hooks/useMediaQuery')>()),
  useMediaQuery: vi.fn(() => false),
}))

const nb = (s: string | null | undefined) => s?.replace(/ /g, ' ')
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

const modules: PermissionModule[] = [{ code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions: ['view', 'edit'], hidden: false, description: 'Canais de venda.' }]
const nav: NavigationValue = { ...buildNavigation(modules, true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} }

async function renderUi(ui: () => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider><NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider></ThemeProvider></QueryClientProvider>)
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const overview = (over: Partial<PayoutOverviewDto> = {}): PayoutOverviewDto => ({
  accounts: [{ accountId: 'acc-1', name: 'Loja Teste', channel: 'test', ready: true, notReadyMessage: null, readsByApi: true, acceptsFile: true }],
  financeReleased: true, anyReady: true, canImport: true, maxFileBytes: 5 * 1024 * 1024, ...over,
})
const week: PayoutWeekRow = { weekStart: '2026-12-07', weekEnd: '2026-12-13', accountId: 'acc-1', accountName: 'Loja Teste', expected: 480, released: 479.5, difference: -0.5, payouts: 2, noDifference: 1, confirmedPercent: 62 }
const row = (over: Partial<PayoutListRow> = {}): PayoutListRow => ({
  id: 'p-1', number: 'REP-2026-0001', accountId: 'acc-1', accountName: 'Loja Teste', periodFrom: '2026-12-09', periodTo: '2026-12-09', source: 'Api', uploadedByName: null,
  expected: 240, released: 239.5, difference: -0.5, situation: 'WithDifference', lines: 2, lateMovements: 0, importedAt: '2026-12-10T09:00:00Z', ...over,
})

afterEach(() => vi.clearAllMocks())

describe('Repasses: regras de texto (CA 7, 13 e 15)', () => {
  it('a diferença sempre tem sinal e valor', () => {
    expect(nb(signedMoney(-0.5))).toBe('−R$ 0,50')
    expect(nb(signedMoney(1))).toBe('+R$ 1,00')
    expect(nb(signedMoney(0))).toBe('R$ 0,00')
  })

  it('situações em texto, o selo do arquivo, a cobertura e a semana', () => {
    expect(situationLook('ToCheck').label).toBe('Repasse ainda não conferido')
    expect(situationLook('NoDifference')).toEqual({ label: 'Sem diferença', tone: 'ok' })
    expect(situationLook('WithDifference').label).toBe('Com diferença')
    expect(situationLook('Confirmed').label).toBe('Confirmado')
    expect(uploadedSeal('File', 'Ana')).toBe('arquivo enviado por Ana')
    expect(uploadedSeal('File', null)).toBe('arquivo enviado por usuário removido')
    expect(uploadedSeal('Api', 'Ana')).toBeNull()
    expect(coveragePhrase(62)).toBe('62% já confirmado pelo repasse')
    expect(coveragePhrase(null)).toBeNull()
    expect(weekLabel('2026-12-07', '2026-12-13')).toBe('7 a 13/12')
    expect(weekLabel('2026-12-28', '2027-01-03')).toBe('28/12 a 03/01')
  })
})

describe('Repasses: tela (CA 3, 13, 14, 15 e 19)', () => {
  it('sem "Onde o dinheiro cai", só a Previsão e o aviso com o link', async () => {
    vi.mocked(api.useGetChannelPayoutOverview).mockReturnValue(query(overview({
      anyReady: false, accounts: [{ accountId: 'acc-1', name: 'Loja Teste', channel: 'test', ready: false, notReadyMessage: NOT_READY, readsByApi: true, acceptsFile: true }],
    })))
    vi.mocked(api.useListChannelPayoutForecast).mockReturnValue(query([]))
    await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText(NOT_READY)).not.toBeNull()
    expect(screen.getByRole('tab', { name: FORECAST_TAB })).not.toBeNull()
    expect(screen.queryByRole('tab', { name: PAYOUTS_TAB })).toBeNull()
    expect(screen.queryByText(SEND_FILE)).toBeNull()
  })

  it('visão por semana com esperado, repassado, diferença e cobertura; vazio e erro', async () => {
    vi.mocked(api.useGetChannelPayoutOverview).mockReturnValue(query(overview()))
    vi.mocked(api.useListChannelPayoutWeeks).mockReturnValue(query([week]))
    vi.mocked(api.useListChannelPayoutForecast).mockReturnValue(query([]))
    const { unmount } = await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText('Semana de 7 a 13/12')).not.toBeNull()
    expect(screen.getByText('62% já confirmado pelo repasse')).not.toBeNull()
    expect(nb(screen.getByText(/−R\$/).textContent)).toBe('−R$ 0,50')
    expect(screen.getByText(SEND_FILE)).not.toBeNull()
    unmount()

    vi.mocked(api.useListChannelPayoutWeeks).mockReturnValue(query([]))
    const empty = await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText(PAYOUTS_EMPTY)).not.toBeNull()
    empty.unmount()

    vi.mocked(api.useListChannelPayoutWeeks).mockReturnValue(query(undefined, { isError: true }))
    await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText(PAYOUTS_ERROR)).not.toBeNull()
  })

  it('no celular, o envio de arquivo fica "Disponível no computador"', async () => {
    vi.mocked(useMediaQuery).mockReturnValue(true)
    vi.mocked(api.useGetChannelPayoutOverview).mockReturnValue(query(overview()))
    vi.mocked(api.useListChannelPayoutWeeks).mockReturnValue(query([week]))
    vi.mocked(api.useListChannelPayoutForecast).mockReturnValue(query([]))
    await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText(new RegExp(DESKTOP_ONLY))).not.toBeNull()
    vi.mocked(useMediaQuery).mockReturnValue(false)
  })

  it('cartão do repasse com o selo do arquivo e a situação em texto', async () => {
    await renderUi(() => <ul><PayoutCard payout={row({ source: 'File', uploadedByName: 'Ana', situation: 'NoDifference' })} /><WeekCard week={week} onOpen={vi.fn()} /></ul>)
    expect(screen.getByText('arquivo enviado por Ana')).not.toBeNull()
    expect(screen.getAllByText('Sem diferença').length).toBeGreaterThan(1)
    expect(screen.getByText('REP-2026-0001')).not.toBeNull()
  })

  it('detalhe: pedidos, diferença dentro da tolerância, sem pedido, despesas e extrato', async () => {
    const detail: PayoutDetailDto = {
      id: 'p-1', number: 'REP-2026-0001', accountId: 'acc-1', accountName: 'Loja Teste', periodFrom: '2026-12-09', periodTo: '2026-12-09', source: 'File', uploadedByName: 'Ana',
      requiresStatement: true, situation: 'WithDifference', expected: 240, released: 249.5, difference: 9.5, totalIn: 249.5, totalOut: 0, totalNet: 249.5, tolerancePerOrder: 1,
      orders: [{ channelOrderId: 'o-1', externalOrderId: '2000001', expected: 240, released: 239.5, difference: -0.5, match: 'WithinTolerance', differenceText: 'Diferença -R$ 0,50 (dentro da tolerância)',
        releases: [{ externalRef: 'R1', kind: 'OrderRelease', kindLabel: 'Liberação do pedido', feeKind: 'Commission', feeKindLabel: 'Comissão', gross: 299.5, fee: 60, net: 239.5, releasedOn: '2026-12-09' }] }],
      withoutOrder: [{ externalRef: 'A1', kind: 'Adjustment', kindLabel: 'Ajuste', feeKind: null, feeKindLabel: null, gross: 0, fee: 0, net: 10, releasedOn: '2026-12-09' }],
      expenses: [{ feeKind: 'Commission', label: 'Comissão', ledgerAccountName: null, amount: 60 }],
      statementLine: null, statementSearched: true, fileAttachmentId: null, attachmentPurgedAt: null, lateMovements: 0, importedAt: '2026-12-10T09:00:00Z', confirmedAt: null,
    }
    await renderUi(() => <PayoutDetail payout={detail} />)
    expect(screen.getByText('Com diferença')).not.toBeNull()
    expect(screen.getByText('arquivo enviado por Ana')).not.toBeNull()
    expect(screen.getByText('Diferença -R$ 0,50 (dentro da tolerância)')).not.toBeNull()
    expect(screen.getByText('Movimentações sem pedido')).not.toBeNull()
    expect(screen.getByText('Escolha a conta para lançar comissão')).not.toBeNull()
    expect(screen.getByText(NO_STATEMENT)).not.toBeNull()
  })
})
