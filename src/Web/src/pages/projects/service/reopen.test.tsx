import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ProjectStageReopenPreview, ProjectStagesView, ProjectStageView } from '@/api/generated/model'
import type { NavModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { riskDaysError } from '../../settings/parameters/stage-risk'
import { ProjectStagesTab } from './ProjectStagesTab'
import { canReopen, projectDelayLabel, reopenText, stageDelayOf } from './stages'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetProjectStages: vi.fn(),
  useGetProjectStageReopenPreview: vi.fn(),
  reopenProjectStage: vi.fn(),
  useGetProjectMilestonePreview: vi.fn(() => ({ isPending: true })),
}))

const stage = (over: Partial<ProjectStageView> = {}): ProjectStageView => ({
  id: 's1', sequence: 1, code: 'K', name: 'Kickoff', role: 'Execution', status: 'Done', plannedHours: 6, positionId: null, positionName: null, requiresApproval: false,
  responsibleUserId: null, responsibleName: null, plannedStart: null, plannedEnd: null, startedAt: null, completedOn: '2026-11-20', checklistDone: 0, checklistTotal: 0, checklist: [], ...over,
})

const view = (stages: ProjectStageView[]): ProjectStagesView => ({
  projectId: 'p1', stages, templateId: 't1', templateName: 'Implantação', templateRevision: 1, started: true, currentStage: null, canApplyTemplate: false,
  suggestedTemplateId: null, templates: [], version: 9,
})

const preview = (over: Partial<ProjectStageReopenPreview> = {}): ProjectStageReopenPreview => ({
  stages: ['K', 'T'], revertsAcceptance: false, revertsDelivery: false, lines: [], total: null, amountsVisible: false, blockedCode: null, blocked: [], ...over,
})

const module = (code: string, actions: string[]) =>
  ({ code, name: code, area: 'Comercial', released: true, enabled: true, actions, slug: code, aliases: [], path: '/', icon: () => null, tabs: [], locked: false }) as unknown as NavModule

function renderIn(ui: ReactNode, actions = ['view', 'edit', 'approve']) {
  const navigation: NavigationValue = {
    areas: [], all: [module('projects', actions)], tenantName: 'Empresa', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
  }
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <NavigationContext.Provider value={navigation}>{ui}</NavigationContext.Provider>
    </QueryClientProvider>
  ))
}

const mockStages = (data: ProjectStagesView) => vi.mocked(api.useGetProjectStages).mockReturnValue({ isPending: false, isError: false, data } as never)
const mockPreview = (data: ProjectStageReopenPreview) =>
  vi.mocked(api.useGetProjectStageReopenPreview).mockReturnValue({ isPending: false, isError: false, data } as never)

describe('etapa atrasada e em risco (EXE-03c CA 6)', () => {
  afterEach(() => vi.clearAllMocks())

  it('faixa lateral e chip: Atrasada em vermelho, Em risco em âmbar com a dica', async () => {
    mockStages(view([
      stage({ status: 'InProgress', completedOn: null, plannedEnd: '2026-11-01', delay: 'Late' }),
      stage({ id: 's2', sequence: 2, code: 'T', name: 'Treinamento', status: 'Waiting', completedOn: null, plannedEnd: '2026-12-01', delay: 'AtRisk' }),
    ]))
    renderIn(<ProjectStagesTab projectId="p1" contractId="k1" />)
    const table = await screen.findByRole('table')
    const rows = within(table).getAllByRole('row')
    expect(rows[1].className).toContain('border-l-crit')
    expect(rows[2].className).toContain('border-l-warn')
    expect(within(table).getByText('Atrasada')).not.toBeNull()
    expect(within(table).getByText('Em risco')).not.toBeNull()
    expect(within(table).getByRole('button', { name: /Em risco/ })).not.toBeNull()
  })

  it('textos de apoio do prazo e do parâmetro', () => {
    expect(stageDelayOf('None')).toBeNull()
    expect(stageDelayOf('Late')?.tone).toBe('crit')
    expect(projectDelayLabel('Late')).toBe('Atrasado')
    expect(projectDelayLabel('AtRisk')).toBe('Em risco')
    expect(projectDelayLabel(null)).toBeNull()
    expect(riskDaysError('31')).toBe('Informe de 0 a 30 dias.')
    expect(riskDaysError('')).toBe('Informe de 0 a 30 dias.')
    expect(riskDaysError('0')).toBeUndefined()
  })
})

describe('reabrir etapa (EXE-03c CA 1 a 5)', () => {
  afterEach(() => vi.clearAllMocks())

  it('bloqueado: botão desabilitado com o motivo de cada etapa e "Fazer aditivo"', async () => {
    mockStages(view([stage(), stage({ id: 's2', sequence: 2, code: 'T', name: 'Treinamento' })]))
    mockPreview(preview({ blockedCode: 'stage_locked', blocked: ['A etapa T: a parcela já foi recebida ou cobrada.'] }))
    renderIn(<ProjectStagesTab projectId="p1" contractId="k1" projectStatus="InProgress" />)
    const table = await screen.findByRole('table')
    fireEvent.click(within(table).getAllByRole('button', { name: 'Reabrir etapa' })[0])
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText('A etapa T: a parcela já foi recebida ou cobrada.')).not.toBeNull()
    expect((within(dialog).getByRole('button', { name: 'Reabrir etapa' }) as HTMLButtonElement).disabled).toBe(true)
    expect(within(dialog).getByRole('link', { name: 'Fazer aditivo' })).not.toBeNull()
    expect(api.reopenProjectStage).not.toHaveBeenCalled()
  })

  it('livre: mostra o efeito e reabre com o motivo, a versão e a situação vista', async () => {
    mockStages(view([stage(), stage({ id: 's2', sequence: 2, code: 'T', name: 'Treinamento' })]))
    mockPreview(preview({ stages: ['K', 'T', 'G'], revertsDelivery: true, lines: [{ sequence: 2, description: 'Kickoff', triggerEvent: 'StageCompleted', label: 'K', compatibility: false, amount: null, dueDate: null }] }))
    vi.mocked(api.reopenProjectStage).mockResolvedValue(view([]) as never)
    renderIn(<ProjectStagesTab projectId="p1" contractId="k1" projectStatus="Delivered" />)
    const table = await screen.findByRole('table')
    fireEvent.click(within(table).getAllByRole('button', { name: 'Reabrir etapa' })[0])
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByText('K volta a Em andamento; T e G voltam a Aguardando.')).not.toBeNull()
    expect(within(dialog).getByText('A entrega é desfeita: o projeto volta a Em execução.')).not.toBeNull()
    expect(within(dialog).getByText(/A parcela Kickoff volta a aguardar/)).not.toBeNull()
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'Refazer o kickoff' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reabrir etapa' }))
    await waitFor(() => expect(api.reopenProjectStage).toHaveBeenCalledWith('p1', 's1', { version: 9, expectedStatus: 'Delivered', reason: 'Refazer o kickoff' }, expect.anything()))
  })

  it('sem projects.approve, sem o botão; regras e texto do efeito', async () => {
    mockStages(view([stage()]))
    renderIn(<ProjectStagesTab projectId="p1" />, ['view', 'edit'])
    await screen.findByRole('table')
    expect(screen.queryByRole('button', { name: 'Reabrir etapa' })).toBeNull()
    const can = () => true
    expect(canReopen({ status: 'Done' }, 'Closed', can)).toBe(false)
    expect(canReopen({ status: 'InProgress' }, 'InProgress', can)).toBe(false)
    expect(reopenText(['A'])).toBe('A volta a Em andamento.')
    expect(reopenText(['K', 'T'])).toBe('K volta a Em andamento; T volta a Aguardando.')
  })
})
