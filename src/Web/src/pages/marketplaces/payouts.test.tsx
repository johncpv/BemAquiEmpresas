import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { PayoutConfirmationPreview, PayoutDetailDto, PayoutListRow, PayoutOverviewDto, PayoutWeekRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { PayoutDetail } from './ChannelPayoutPage'
import { ChannelPayoutsPage, PayoutCard, PayoutList, WeekCard } from './ChannelPayoutsPage'
import {
  CONFIRM, coveragePhrase, LINE_CHOICE, statementLineText, DESKTOP_ONLY, effectText, FEE_SEAL, manyResultText, NEXT_STEP_CONFIRM, SEE_RESULT, SELF_CONFIRMED, UNDO, FORECAST_TAB, NO_STATEMENT, NOT_READY, OPENS_NEW_TAB, REPORT_GENERATING, UNREADABLE, PAYOUTS_EMPTY, PAYOUTS_ERROR, PAYOUTS_TAB, SEND_FILE, signedMoney, situationLook, uploadedSeal, weekLabel,
} from './payouts'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelPayoutOverview: vi.fn(),
  useListChannelPayoutWeeks: vi.fn(),
  useListChannelPayouts: vi.fn(),
  useListChannelPayoutForecast: vi.fn(),
  previewChannelPayoutConfirmation: vi.fn(),
  previewChannelPayoutConfirmations: vi.fn(),
  confirmChannelPayout: vi.fn(),
  confirmChannelPayouts: vi.fn(),
  undoChannelPayoutConfirmation: vi.fn(),
  uploadChannelPayoutFile: vi.fn(),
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
const approver: NavigationValue = { ...buildNavigation([{ ...modules[0], actions: ['view', 'edit', 'approve'] }], true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} }

async function renderUi(ui: () => ReactNode, value: NavigationValue = nav) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => <QueryClientProvider client={client}><ThemeProvider><NavigationContext.Provider value={value}>{ui()}</NavigationContext.Provider></ThemeProvider></QueryClientProvider>)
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
  expected: 240, released: 239.5, difference: -0.5, situation: 'WithDifference', lines: 2, lateMovements: 0, importedAt: '2026-12-10T09:00:00Z', version: 1, ...over,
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

  it('relatório sendo gerado e arquivo não reconhecido com o link para baixar de novo', async () => {
    const account = { accountId: 'acc-1', name: 'Loja Teste', channel: 'test', ready: true, notReadyMessage: null, readsByApi: true, acceptsFile: true, channelName: 'Canal Teste', reportPageUrl: 'https://canal.example/relatorios', reportGenerating: true }
    vi.mocked(api.useGetChannelPayoutOverview).mockReturnValue(query(overview({ accounts: [account] })))
    vi.mocked(api.useListChannelPayoutWeeks).mockReturnValue(query([week]))
    vi.mocked(api.useListChannelPayoutForecast).mockReturnValue(query([]))
    vi.mocked(api.uploadChannelPayoutFile).mockRejectedValue(new ApiError(422, { code: 'payout_unreadable', detail: 'x' }))
    const { container } = await renderUi(() => <ChannelPayoutsPage />)
    expect(screen.getByText(REPORT_GENERATING)).not.toBeNull()
    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    fireEvent.change(input, { target: { files: [new File(['a'], 'r.csv', { type: 'text/csv' })] } })
    await waitFor(() => expect(screen.getByText(UNREADABLE('Canal Teste'))).not.toBeNull())
    const link = screen.getAllByRole('link').find((a) => a.textContent?.includes(OPENS_NEW_TAB))
    expect(link?.getAttribute('href')).toBe('https://canal.example/relatorios')
    expect(link?.getAttribute('target')).toBe('_blank')
    expect(link?.getAttribute('rel')).toContain('noopener')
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
      version: 3, confirmedByName: null, selfConfirmed: false, undoneAt: null, undoReason: null, canApprove: false,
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

const baseDetail = (over: Partial<PayoutDetailDto> = {}): PayoutDetailDto => ({
  id: 'p-1', number: 'REP-2026-0001', accountId: 'acc-1', accountName: 'Loja Teste', periodFrom: '2026-12-09', periodTo: '2026-12-09', source: 'Api', uploadedByName: null,
  requiresStatement: false, situation: 'NoDifference', expected: 240, released: 240, difference: 0, totalIn: 240, totalOut: 0, totalNet: 240, tolerancePerOrder: 0,
  orders: [], withoutOrder: [], expenses: [], statementLine: null, statementSearched: true, fileAttachmentId: null, attachmentPurgedAt: null, lateMovements: 0,
  importedAt: '2026-12-10T09:00:00Z', confirmedAt: null, version: 3, confirmedByName: null, selfConfirmed: false, undoneAt: null, undoReason: null, canApprove: true, ...over,
})

const preview = (over: Partial<PayoutConfirmationPreview> = {}): PayoutConfirmationPreview => ({
  id: 'p-1', number: 'REP-2026-0001', version: 3, canConfirm: true, noDifference: true, titles: 1, cash: 240, expenses: 60, acceptedDifference: 0, leftOpen: 0,
  expenseLines: [{ feeKind: 'Commission', label: 'Comissão', ledgerAccountName: '4.1 Tarifas', amount: 60 }], differences: [], noOrderCount: 0, noOrderTotal: 0, blocks: [],
  requiresStatement: false, statementLine: { id: 'l-1', date: '2026-12-09', amount: 240, reconciled: false }, feeAccountsToConfirm: true, selfConfirmAllowed: false, statementLines: [], ...over,
} as PayoutConfirmationPreview)

describe('Repasses: confirmar (MKT-00m2 CA 7, 8, 9, 18 e 20)', () => {
  it('textos do efeito e do resultado do conjunto', () => {
    expect(nb(effectText({ titles: 3, cash: 720, expenses: 180, acceptedDifference: 0 })))
      .toBe('Serão baixados 3 títulos contra o canal, no valor de R$ 720,00, e lançadas despesas de R$ 180,00. Diferença aceita: R$ 0,00.')
    expect(nb(effectText({ titles: 1, cash: 240, expenses: 60, acceptedDifference: 10 }))).toMatch(/^Será baixado 1 título/)
    expect(manyResultText(7, 1)).toBe('7 repasses confirmados. 1 com problema: ver')
    expect(manyResultText(1, 0)).toBe('1 repasse confirmado.')
  })

  it('detalhe: quem aprova vê "Confirmar repasse" com o efeito e o selo da contadora; quem não aprova, não', async () => {
    vi.mocked(api.previewChannelPayoutConfirmation).mockResolvedValue(preview())
    await renderUi(() => <PayoutDetail payout={baseDetail()} />)
    fireEvent.click(screen.getByRole('button', { name: CONFIRM }))
    await waitFor(() => expect(nb(screen.getByText(/Será baixado 1 título/).textContent)).toContain('R$ 240,00'))
    expect(screen.getByText(FEE_SEAL)).not.toBeNull()
    vi.mocked(api.confirmChannelPayout).mockResolvedValue({ id: 'p-1', number: 'REP-2026-0001', situation: 'Confirmed', titles: 1, cash: 240, expenses: 60, selfConfirmed: false })
    const buttons = screen.getAllByRole('button', { name: CONFIRM })
    fireEvent.click(buttons[buttons.length - 1])
    await waitFor(() => expect(api.confirmChannelPayout).toHaveBeenCalledWith('p-1', expect.objectContaining({ version: 3 })))
  })

  it('detalhe: com duas linhas do mesmo valor, a pessoa escolhe a do saque e a escolha vai na confirmação (revisão M4)', async () => {
    expect(nb(statementLineText({ date: '2026-12-09', amount: 240 }))).toBe('09/12/2026 · R$ 240,00')
    const lines = [{ id: 'l-1', date: '2026-12-09', amount: 240, reconciled: false }, { id: 'l-2', date: '2026-12-11', amount: 240, reconciled: false }]
    vi.mocked(api.previewChannelPayoutConfirmation).mockResolvedValue(preview({ statementLines: lines }))
    vi.mocked(api.confirmChannelPayout).mockResolvedValue({ id: 'p-1', number: 'REP-2026-0001', situation: 'Confirmed', titles: 1, cash: 240, expenses: 60, selfConfirmed: false })
    await renderUi(() => <PayoutDetail payout={baseDetail()} />)
    fireEvent.click(screen.getByRole('button', { name: CONFIRM }))
    const select = await screen.findByRole('combobox', { name: new RegExp(LINE_CHOICE) })
    fireEvent.change(select, { target: { value: 'l-2' } })
    await waitFor(() => expect(api.previewChannelPayoutConfirmation).toHaveBeenLastCalledWith('p-1', expect.objectContaining({ statementLineId: 'l-2' })))
    const buttons = screen.getAllByRole('button', { name: CONFIRM })
    fireEvent.click(buttons[buttons.length - 1])
    await waitFor(() => expect(api.confirmChannelPayout).toHaveBeenCalledWith('p-1', expect.objectContaining({ decisions: expect.objectContaining({ statementLineId: 'l-2' }) })))
  })

  it('detalhe: sem a permissão não há ação; no celular, só leitura; confirmado oferece desfazer e o resultado', async () => {
    const none = await renderUi(() => <PayoutDetail payout={baseDetail({ canApprove: false })} />)
    expect(screen.queryByRole('button', { name: CONFIRM })).toBeNull()
    none.unmount()

    vi.mocked(useMediaQuery).mockReturnValue(true)
    const phone = await renderUi(() => <PayoutDetail payout={baseDetail()} />)
    expect(screen.getByText(new RegExp(`${CONFIRM}: ${DESKTOP_ONLY}`))).not.toBeNull()
    phone.unmount()
    vi.mocked(useMediaQuery).mockReturnValue(false)

    await renderUi(() => <PayoutDetail payout={baseDetail({ situation: 'Confirmed', confirmedAt: '2026-12-10T10:00:00Z', confirmedByName: 'Bia', selfConfirmed: true })} />)
    expect(screen.getByRole('button', { name: UNDO })).not.toBeNull()
    expect(screen.getByText(SELF_CONFIRMED)).not.toBeNull()
    expect(screen.getByRole('link', { name: SEE_RESULT })).not.toBeNull()
  })

  it('lista: nada vem marcado; só "Sem diferença" é marcável; a barra soma a seleção e o resultado sai em aria-live', async () => {
    vi.mocked(api.useListChannelPayouts).mockReturnValue(query({ items: [row({ id: 'p-1', situation: 'NoDifference' }), row({ id: 'p-2', number: 'REP-2026-0002' })], total: 2, page: 1, pageSize: 25 }))
    vi.mocked(api.useGetChannelPayoutOverview).mockReturnValue(query(overview()))
    vi.mocked(api.useListChannelPayoutForecast).mockReturnValue(query([]))
    vi.mocked(api.previewChannelPayoutConfirmations).mockResolvedValue([preview()])
    vi.mocked(api.confirmChannelPayouts).mockResolvedValue({ confirmed: 1, failed: 0, items: [{ id: 'p-1', number: 'REP-2026-0001', confirmed: true, code: null, message: null, action: null }] })
    await renderUi(() => <PayoutList search={{ visao: 'repasse' }} onPage={vi.fn()} onClearWeek={vi.fn()} onClearSituation={vi.fn()} />, approver)
    const boxes = screen.getAllByRole('checkbox')
    expect(boxes).toHaveLength(1)
    expect((boxes[0] as HTMLInputElement).checked).toBe(false)
    expect(screen.queryByRole('button', { name: NEXT_STEP_CONFIRM(1) })).toBeNull()
    fireEvent.click(boxes[0])
    fireEvent.click(screen.getByRole('button', { name: NEXT_STEP_CONFIRM(1) }))
    await waitFor(() => expect(nb(screen.getByText(/Será baixado 1 título/).textContent)).toContain('R$ 240,00'))
    const confirm = screen.getAllByRole('button', { name: NEXT_STEP_CONFIRM(1) })
    fireEvent.click(confirm[confirm.length - 1])
    await waitFor(() => expect(screen.getByText('1 repasse confirmado.')).not.toBeNull())
    expect(api.confirmChannelPayouts).toHaveBeenCalledWith({ items: [{ id: 'p-1', version: 3 }] })
  })
})
