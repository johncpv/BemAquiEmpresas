import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { PartnerAppChecklistView, PartnerAppDetail } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { HomologationTab } from './HomologationTab'
import { checklistProgress, checklistState, MOVES } from './partner-app-rules'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetPartnerAppChecklist: vi.fn(),
  markPartnerAppChecklistItem: vi.fn(),
  unmarkPartnerAppChecklistItem: vi.fn(),
  movePartnerApp: vi.fn(),
}))

const app = {
  id: 'a1', clientId: 'aplicativo-exemplo', name: 'Aplicativo Exemplo', description: '', hasLogo: false, technicalContactName: 'Contato', technicalContactEmail: 'contato@exemplo.com',
  technicalContactPhone: null, startUrl: 'https://exemplo.com/inicio', redirectUris: ['https://exemplo.com/retorno'], webhookUrl: '', requiresPairing: false,
  allowedScopes: ['finance.create'], eventTypes: [], status: 'Certifying', statusReason: null, statusChangedAt: '2026-12-05T10:00:00Z', statusChangedBy: 'Admin', everPromoted: true,
  version: 9, nextStep: 'Homologated', problems: {}, hasLiveTestSecret: true, hasLiveProductionSecret: false, releasedTenants: 1, createdAt: '2026-12-03T09:00:00Z',
} as PartnerAppDetail

function checklist(overrides: Partial<PartnerAppChecklistView> = {}): PartnerAppChecklistView {
  return {
    clientId: app.clientId, status: 'Certifying', windowDays: 30, checkedAt: '2026-12-07T12:00:00Z', version: 9,
    sandboxes: [{ key: 'sbx-exemplo', name: 'Empresa de teste', read: true }],
    items: [
      { code: '5', title: 'Enviou lote de liquidação, reenviou um corrigido e usou ajuste', checkedBy: 'Sistema', kind: 'Automatic', state: 'Fulfilled',
        evidence: [{ at: '2026-12-06T15:20:00Z', text: 'POST /api/v1/integration/settlement-batches (linha ajuste)' }], missing: [], mark: null, canMark: false },
      { code: '6', title: 'Teve um fechamento recusado, corrigiu e teve um aceito', checkedBy: 'Sistema', kind: 'Automatic', state: 'Pending',
        evidence: [], missing: ['Ter um fechamento aceito'], mark: null, canMark: false },
      { code: '11', title: 'Tem fila de envio: a operação dele não para com o ERP fora', checkedBy: 'Declaração do parceiro + teste guiado', kind: 'Manual', state: 'Manual',
        evidence: [], missing: ['Marcar como conferido, com a observação do que foi visto'], mark: null, canMark: true },
    ],
    pending: 2, canPromote: false, promoteBlockedReason: 'Falta cumprir os itens 6 e 11 do checklist.',
    ...overrides,
  }
}

function render(view: PartnerAppChecklistView, target: PartnerAppDetail = app) {
  vi.mocked(api.useGetPartnerAppChecklist).mockReturnValue({ isPending: false, isError: false, isFetching: false, data: view, refetch: vi.fn() } as never)
  const onChanged = vi.fn().mockResolvedValue(undefined)
  const goTab = vi.fn()
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  renderWithRouter(() => (
    <QueryClientProvider client={client}><ThemeProvider><HomologationTab app={target} onChanged={onChanged} goTab={goTab} /></ThemeProvider></QueryClientProvider>
  ))
  return { onChanged, goTab }
}

afterEach(() => vi.clearAllMocks())

describe('regras do checklist de homologação', () => {
  it('traduz a situação e conta só o que se aplica', () => {
    expect(checklistState('Fulfilled')).toEqual({ label: 'Cumprido', tone: 'ok' })
    expect(checklistState('Pending').label).toBe('Pendente')
    expect(checklistState('Manual').label).toBe('Manual')
    expect(checklistProgress([{ state: 'Fulfilled' }, { state: 'Pending' }, { state: 'NotApplicable' }])).toEqual({ done: 1, total: 2 })
    expect(MOVES.Certifying[0]).toMatchObject({ to: 'Homologated', verb: 'Promover a Homologado', totp: true, reason: 'note' })
  })
})

describe('aba Homologação', () => {
  it('mostra cada item com a situação e a evidência, e o botão de promover desabilitado com o motivo', async () => {
    render(checklist())
    expect(await screen.findByText('1 de 3')).toBeTruthy()
    expect(within(screen.getByRole('list', { name: 'Itens do checklist' })).getByText('Manual')).toBeTruthy()
    expect(screen.getByText('Cumprido')).toBeTruthy()
    expect(screen.getByText('Pendente')).toBeTruthy()
    expect(screen.getByText('POST /api/v1/integration/settlement-batches (linha ajuste)')).toBeTruthy()
    expect(screen.getByText('Falta: Ter um fechamento aceito')).toBeTruthy()
    const promote = screen.getByRole('button', { name: 'Promover a Homologado' }) as HTMLButtonElement
    expect(promote.disabled).toBe(true)
    expect(screen.getByText('Falta cumprir os itens 6 e 11 do checklist.')).toBeTruthy()
  })

  it('marca o item manual com a observação', async () => {
    vi.mocked(api.markPartnerAppChecklistItem).mockResolvedValue(checklist())
    const { onChanged } = render(checklist())
    fireEvent.click(await screen.findByRole('button', { name: 'Marcar como conferido' }))
    fireEvent.change(screen.getByLabelText('Observação (o que foi conferido)'), { target: { value: 'Fila de envio vista na demonstração.' } })
    fireEvent.click(screen.getAllByRole('button', { name: 'Marcar como conferido' }).at(-1)!)
    await waitFor(() => expect(api.markPartnerAppChecklistItem).toHaveBeenCalledWith(app.clientId, '11', { note: 'Fila de envio vista na demonstração.' }))
    await waitFor(() => expect(onChanged).toHaveBeenCalled())
  })

  it('com tudo cumprido, promove com a observação e o código do autenticador', async () => {
    vi.mocked(api.movePartnerApp).mockResolvedValue({ app: { ...app, status: 'Homologated' }, applied: null })
    render(checklist({ canPromote: true, promoteBlockedReason: null, pending: 0 }))
    const promote = (await screen.findAllByRole('button', { name: 'Promover a Homologado' }))[0] as HTMLButtonElement
    expect(promote.disabled).toBe(false)
    fireEvent.click(promote)
    fireEvent.change(screen.getByLabelText('Observação (o que foi conferido)'), { target: { value: 'Checklist cumprido.' } })
    fireEvent.change(screen.getByPlaceholderText('6 números'), { target: { value: '123456' } })
    fireEvent.click(screen.getAllByRole('button', { name: 'Promover a Homologado' }).at(-1)!)
    await waitFor(() => expect(api.movePartnerApp).toHaveBeenCalledWith(app.clientId, { to: 'Homologated', reason: 'Checklist cumprido.', totpCode: '123456', version: 9 }))
  })

  it('sem empresa de teste, oferece liberar uma; homologado, oferece gerar a credencial de produção', async () => {
    const first = render(checklist({ sandboxes: [] }))
    fireEvent.click(await screen.findByRole('button', { name: 'Liberar empresa de teste' }))
    expect(first.goTab).toHaveBeenCalledWith('empresas')
  })

  it('homologado: o próximo passo é a credencial de produção', async () => {
    const { goTab } = render(checklist({ status: 'Homologated', canPromote: false }), { ...app, status: 'Homologated' })
    fireEvent.click(await screen.findByRole('button', { name: 'Gerar credencial de produção' }))
    expect(goTab).toHaveBeenCalledWith('credenciais')
  })
})
