import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { Outlet, RouterProvider, createMemoryHistory, createRootRoute, createRoute, createRouter } from '@tanstack/react-router'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ConfiguratorDetail, QuestionDoc, RevisionView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfiguratorPage } from './ConfiguratorPage'

const state = vi.hoisted(() => ({ detail: undefined as unknown, revision: undefined as unknown, tablet: true, save: vi.fn(), current: vi.fn() }))

vi.mock('@/api/generated/bemaqui', () => ({
  useGetConfigurator: () => ({ isPending: false, isError: false, data: state.detail, refetch: vi.fn() }),
  useGetConfiguratorRevision: () => ({ isPending: false, isError: false, data: state.revision, refetch: vi.fn() }),
  useGetConfiguratorReleasePreview: () => ({ isPending: true, isError: false, data: undefined, refetch: vi.fn() }),
  useGetConfiguratorHistory: () => ({ isPending: true, isError: false, data: undefined, refetch: vi.fn() }),
  getGetConfiguratorQueryKey: (id: string) => ['configurator', id],
  getGetConfiguratorRevisionQueryKey: (id: string, rev: string) => ['configurator', id, rev],
  getListConfiguratorsQueryKey: () => ['configurators'],
  saveConfiguratorRevision: (...args: unknown[]) => state.save(...args),
  getConfiguratorRevision: (...args: unknown[]) => state.current(...args),
  useListRuleKinds: () => ({ data: undefined }), useGetFormulaReference: () => ({ data: undefined }), analyzeConfiguratorFormula: vi.fn(), previewConfiguratorRename: vi.fn(async () => ({ renames: [], formulas: [] })), useCompareConfiguratorRevisions: () => ({ isPending: true, isError: false, data: undefined, refetch: vi.fn() }), deleteConfiguratorVariable: vi.fn(),
  searchConfiguratorItems: vi.fn(async () => []), resolveConfiguratorItems: vi.fn(async () => []),
  simulateConfiguratorRevision: vi.fn(), reviseConfiguratorRevision: vi.fn(), releaseConfiguratorRevision: vi.fn(), discardConfiguratorRevision: vi.fn(), validateConfiguratorConstants: vi.fn(),
  deleteConfigurator: vi.fn(), inactivateConfigurator: vi.fn(), activateConfigurator: vi.fn(), updateConfigurator: vi.fn(),
}))
vi.mock('@/pages/use-can', () => ({ useCan: () => true }))
vi.mock('@/hooks/useMediaQuery', () => ({ useMediaQuery: () => state.tablet, MOBILE: '(max-width: 640px)' }))
vi.mock('@/shell/PageHeading', () => ({ PageHeading: ({ title, actions, meta }: { title: string; actions?: unknown; meta?: unknown }) => <header><h1>{title}</h1>{meta as never}{actions as never}</header> }))
vi.mock('@/help/help-context', () => ({ useHelpTab: () => undefined }))

const question = (id: string, label: string): QuestionDoc => ({
  id, key: id, label, kind: 'Decimal', unitLabel: 'mm', isRequired: true, min: null, max: null, options: null, defaultValue: null, groupName: null, answeredBy: 'Sales',
  isCommercial: false, inSpecification: true, checkOnQuality: false, helpText: null,
})
const revision = (questions: QuestionDoc[], version = 1): RevisionView => ({
  id: 'rev1', configuratorId: 'c1', revision: 0, status: 'Draft', isReadOnly: false, definition: { schemaVersion: 1, questions, constants: [] }, tables: [], insights: { usage: [], lines: [] }, definitionHash: 'h',
  releasedAt: null, releasedByName: null, updatedAt: '2026-12-03T10:00:00Z', version, userNames: {}, items: [], health: { questions: questions.length, constants: 0, constantsToValidate: 0, constantsEmpty: 0, tables: 0, emptyValueCells: 0, inactiveItems: 0 },
})
const detail: ConfiguratorDetail = {
  id: 'c1', code: 'PORTAO', name: 'Portão sob medida', description: null, responsibilityNotice: 'Aviso.', isActive: true, version: 1, createdAt: '2026-12-01T10:00:00Z',
  releasedRevisionId: null, draftRevisionId: 'rev1', canDelete: true, revisions: [],
}

function renderEditor() {
  const root = createRootRoute({ component: Outlet })
  const editor = createRoute({ getParentRoute: () => root, path: '/', component: ConfiguratorPage })
  const other = createRoute({ getParentRoute: () => root, path: '/fora', component: () => <p>Outra tela</p> })
  const router = createRouter({ routeTree: root.addChildren([editor, other]), history: createMemoryHistory({ initialEntries: ['/'] }) })
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>)
  return router
}

const toggle = async () => (await screen.findAllByRole('button', { name: /Largura do vão/ })).find((b) => b.hasAttribute('aria-expanded')) as HTMLElement

const edit = async (label: string) => {
  fireEvent.click(await toggle())
  fireEvent.change(await screen.findByLabelText('Rótulo'), { target: { value: label } })
}

describe('editor do configurador (CFG-01b)', () => {
  beforeEach(() => {
    state.tablet = true
    state.detail = detail
    state.revision = revision([question('q1', 'Largura do vão')])
    state.save = vi.fn()
    state.current = vi.fn()
  })

  it('mostra o roteiro de montagem com o passo Simular ativo e o primeiro passo com a contagem', async () => {
    renderEditor()
    const nav = await screen.findByRole('navigation', { name: 'Roteiro de montagem' })
    expect(nav.textContent).toContain('1 Perguntas')
    expect(nav.textContent).toContain('1 pergunta')
    expect(nav.textContent).not.toContain("em breve")
    expect(nav.textContent).toContain("6 Simular")
    expect(nav.textContent).toContain('7 Liberar')
  })

  it('sair com alteração não salva avisa com os três verbos; "Continuar editando" fica na tela (CA 27)', async () => {
    const router = renderEditor()
    await edit('Largura do portão')
    await act(async () => { void router.navigate({ to: '/fora' as never }) })
    expect(await screen.findByText('Há alterações não salvas')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Salvar rascunho', hidden: false })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Sair sem salvar' })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Continuar editando' }))
    await waitFor(() => expect(screen.queryByText('Há alterações não salvas')).toBeNull())
    expect(router.state.location.pathname).toBe('/')
    expect((screen.getByLabelText('Rótulo') as HTMLInputElement).value).toBe('Largura do portão')
  })

  it('"Sair sem salvar" segue para a outra tela', async () => {
    const router = renderEditor()
    await edit('Largura do portão')
    await act(async () => { void router.navigate({ to: '/fora' as never }) })
    fireEvent.click(await screen.findByRole('button', { name: 'Sair sem salvar' }))
    expect(await screen.findByText('Outra tela')).toBeTruthy()
  })

  it('409 ao salvar mantém o que foi digitado e oferece "Ver o que mudou" com o resumo (CA 27)', async () => {
    state.save = vi.fn().mockRejectedValue(new ApiError(409, { code: 'concurrency_conflict', detail: 'Outra pessoa alterou.' }))
    state.current = vi.fn().mockResolvedValue(revision([question('q1', 'Largura do vão'), question('q2', 'Altura do vão')], 2))
    renderEditor()
    await edit('Largura do portão')
    fireEvent.click(screen.getAllByRole('button', { name: 'Salvar rascunho' })[0])
    expect(await screen.findByText(/Outra pessoa gravou este rascunho antes de você/)).toBeTruthy()
    expect((screen.getByLabelText('Rótulo') as HTMLInputElement).value).toBe('Largura do portão')
    fireEvent.click(screen.getByRole('button', { name: 'Ver o que mudou' }))
    expect(await screen.findByText('Perguntas: 1 incluída')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Recarregar e descartar o meu' })).toBeTruthy()
  })

  it('422 ao salvar marca o campo com a mensagem do servidor', async () => {
    state.save = vi.fn().mockRejectedValue(new ApiError(422, { detail: 'x', errors: { 'questions[0].label': ['Rótulo repetido.'] } }))
    renderEditor()
    await edit('Largura do portão')
    fireEvent.click(screen.getAllByRole('button', { name: 'Salvar rascunho' })[0])
    expect(await screen.findByText('Rótulo repetido.')).toBeTruthy()
    expect(screen.getByLabelText('Rótulo').getAttribute('aria-invalid')).toBe('true')
  })

  it('abaixo de tablet o editor é só leitura, com o aviso, e sem "Salvar rascunho" (CA 41)', async () => {
    state.tablet = false
    renderEditor()
    expect(await screen.findByText('Para editar o configurador, use um tablet ou um computador.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Salvar rascunho' })).toBeNull()
    fireEvent.click(await toggle())
    expect((await screen.findByLabelText('Rótulo')).matches(':disabled')).toBe(true)
  })

  it('sem pergunta, o vazio oferece "Adicionar a primeira pergunta" (CA 43)', async () => {
    state.revision = revision([])
    renderEditor()
    expect(await screen.findByText('Nenhuma pergunta ainda.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Adicionar a primeira pergunta' }))
    expect(await screen.findByLabelText('Rótulo')).toBeTruthy()
  })
})
