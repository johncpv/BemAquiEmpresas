import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { AccountDetail, LocationDetail, PositionDetail, UnitDetail } from '@/api/generated/model'
import { Field } from '@/components/form/form'
import type { NavModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { PositionPanel } from '@/pages/hr/PositionPanel'
import { LocationPanel } from '@/pages/inventory/LocationPanel'
import { renderWithRouter } from '@/test-utils'
import { QuickCreate } from './QuickCreate'
import type { QuickKindName } from './registry'
import { useQuickCreate } from './use-quick-create'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  createUnit: vi.fn(),
  createAccount: vi.fn(),
  createLocation: vi.fn(),
  createPosition: vi.fn(),
  useListAccounts: vi.fn(() => ({ isPending: false, isError: false, data: [] })),
  useSuggestAccount: vi.fn(() => ({ data: { code: '9', type: null, dreGroup: null } })),
  useListSchedules: vi.fn(() => ({ data: [] })),
  useListPositionWorkCenters: vi.fn(() => ({ data: [] })),
  useGetPositionSalary: vi.fn(() => ({ data: undefined })),
  useGetMissingLaborCosts: vi.fn(() => ({ data: undefined })),
}))

// Os corpos são lazy e a primeira importação (com o cliente gerado) é lenta no ambiente de teste: carrega antes, fora do tempo de cada teste.
beforeAll(async () => {
  await Promise.all([import('./bodies/QuickUnit'), import('./bodies/QuickAccount')])
}, 120_000)

afterEach(() => {
  cleanup()
  vi.mocked(api.createUnit).mockReset()
  vi.mocked(api.createAccount).mockReset()
  vi.mocked(api.createLocation).mockReset()
  vi.mocked(api.createPosition).mockReset()
})

const module = (code: string, actions: string[]) =>
  ({ code, name: code, area: 'Cadastros', released: true, enabled: true, actions, slug: code, aliases: [], path: '/', icon: () => null, tabs: [], locked: false }) as unknown as NavModule

const nav = (actions: string[]): NavigationValue => ({
  areas: [], all: ['inventory', 'finance', 'hr', 'production'].map((c) => module(c, actions)), tenantName: 'Empresa A', status: 'ready', isOwner: false,
  retry: () => undefined, vocabulary: {}, areaLabels: {},
})

function renderUi(actions: string[], ui: () => React.ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <NavigationContext.Provider value={nav(actions)}>{ui()}</NavigationContext.Provider>
    </QueryClientProvider>
  ))
}

/** O "formulário de baixo" de verdade: um <form> com um campo digitado e o campo escolhido pelo cadastro rápido. */
function Host({ kind, onSubmit, params }: { kind: QuickKindName; onSubmit: () => void; params?: Parameters<typeof useQuickCreate>[2] }) {
  const [description, setDescription] = useState('Chapa 2 mm')
  const [chosen, setChosen] = useState('')
  const quick = useQuickCreate(kind, (o) => setChosen(o.label), params)
  return (
    <form onSubmit={(e) => { e.preventDefault(); onSubmit() }}>
      <label>Descrição<input value={description} onChange={(e) => setDescription(e.target.value)} /></label>
      <Field label="Escolhido" action={quick.button}>{(p) => <output {...p}>{chosen || 'Nenhum'}</output>}</Field>
      {quick.panel}
    </form>
  )
}

const unit: UnitDetail = { id: 'un-1', code: 'CX', name: 'Caixa', isActive: true, itemCount: 0 } as unknown as UnitDetail

describe('Cadastro rápido dos cadastros com painel próprio (UX-02b)', () => {
  it('unidade: Enter no painel salva, seleciona a nova e não submete o formulário de baixo (CA 1 a 3 e 6)', async () => {
    vi.mocked(api.createUnit).mockResolvedValue(unit)
    const submit = vi.fn()
    renderUi(['view', 'create'], () => <Host kind="unit" onSubmit={submit} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Nova unidade' }))

    const code = await screen.findByRole('textbox', { name: /Código/ }, { timeout: 10_000 })
    expect(screen.getByRole('dialog', { name: 'Nova unidade' })).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(code))
    fireEvent.change(code, { target: { value: 'cx' } })
    const name = screen.getByRole('textbox', { name: /Nome/ })
    fireEvent.change(name, { target: { value: 'Caixa' } })
    fireEvent.keyDown(name, { key: 'Enter' })

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(api.createUnit).toHaveBeenCalledWith({ code: 'CX', name: 'Caixa' })
    expect(screen.getByText('CX — Caixa')).toBeTruthy()
    expect((screen.getByRole('textbox', { name: 'Descrição' }) as HTMLInputElement).value).toBe('Chapa 2 mm')
    expect(submit).not.toHaveBeenCalled()
  }, 20_000)

  it('conta: o painel já vem com o tipo do campo (receita) e grava pelo mesmo formulário do Plano de contas (CA 2 e 4)', async () => {
    vi.mocked(api.createAccount).mockResolvedValue({ id: 'ac-1', code: '9', name: 'Assistência técnica', type: 'Revenue', acceptsEntries: true, isActive: true } as unknown as AccountDetail)
    renderUi(['view', 'create'], () => <Host kind="account" onSubmit={vi.fn()} params={{ params: { accountType: 'Revenue' } }} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Nova conta' }))
    await screen.findByRole('textbox', { name: /Código/ }, { timeout: 10_000 })
    expect((screen.getByRole('combobox', { name: /Tipo/ }) as HTMLSelectElement).value).toBe('Revenue')
    expect((screen.getByRole('textbox', { name: /Código/ }) as HTMLInputElement).value).toBe('9')
    fireEvent.change(screen.getByRole('textbox', { name: /Nome/ }), { target: { value: 'Assistência técnica' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar conta contábil' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(api.createAccount).toHaveBeenCalledWith(expect.objectContaining({ code: '9', name: 'Assistência técnica', type: 'Revenue', dreGroup: 'GrossRevenue', parentId: null }))
    expect(screen.getByText('9 Assistência técnica')).toBeTruthy()
  }, 40_000)

  it('sem a ação de criar do módulo dono, nenhum dos 7 botões aparece (CA 5)', async () => {
    const kinds: [QuickKindName, string][] = [['unit', 'Nova unidade'], ['account', 'Nova conta'], ['costCenter', 'Novo centro de custo'], ['bankAccount', 'Nova conta bancária'],
      ['position', 'Novo cargo'], ['location', 'Novo local'], ['workCenter', 'Novo centro']]
    renderUi(['view', 'edit'], () => <>{kinds.map(([kind]) => <Field key={kind} label={kind} action={<QuickCreate kind={kind} onCreated={() => undefined} />}>{(p) => <output {...p} />}</Field>)}</>)
    expect(await screen.findByText('workCenter')).toBeTruthy()
    for (const [, label] of kinds) expect(screen.queryByRole('button', { name: label })).toBeNull()
  })
})

describe('Regressão: nada muda para quem não usa o cadastro rápido (UX-02b CA 8)', () => {
  it('tela Locais: criar chama onSaved(true) como antes; Voltar sem alteração fecha direto', async () => {
    vi.mocked(api.createLocation).mockResolvedValue({ id: 'loc-1', code: 'ALM', name: 'Almoxarifado', isDefault: false, isActive: true } as unknown as LocationDetail)
    const onSaved = vi.fn()
    const onClose = vi.fn()
    renderUi(['view', 'create', 'edit'], () => <LocationPanel location={null} onClose={onClose} onSaved={onSaved} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Voltar' }))
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1))
    expect(screen.queryByText('Há alterações não salvas')).toBeNull()

    fireEvent.change(screen.getByRole('textbox', { name: /Código/ }), { target: { value: 'alm' } })
    fireEvent.change(screen.getByRole('textbox', { name: /Nome/ }), { target: { value: 'Almoxarifado' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar local' }))
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(true))
    expect(api.createLocation).toHaveBeenCalledWith({ code: 'ALM', name: 'Almoxarifado', isDefault: false })
  })

  it('tela Cargos: o cargo novo continua aberto depois de salvar (para a faixa salarial), sem fechar o painel', async () => {
    vi.mocked(api.createPosition).mockResolvedValue({ id: 'pos-1', name: 'Soldador', cbo: null, defaultWorkCenterId: null, workScheduleId: null, monthlyHours: 220, isActive: true, activeEmployees: 0, hourlyCost: 0 } as unknown as PositionDetail)
    const onSaved = vi.fn()
    const onClose = vi.fn()
    renderUi(['view', 'create', 'edit'], () => <PositionPanel position={null} chargesPct={0} onClose={onClose} onSaved={onSaved} />)
    fireEvent.change(await screen.findByRole('textbox', { name: /Nome/ }), { target: { value: 'Soldador' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar cargo' }))
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1))
    expect(await screen.findByRole('dialog', { name: 'Cargo Soldador' })).toBeTruthy()
    expect(onClose).not.toHaveBeenCalled()
  })
})
