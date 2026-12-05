import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { ConfiguratorDetail, QuestionDoc, RevisionView, SimComparison, SimulationView } from '@/api/generated/model'
import { ComparisonTable } from './SimulationResult'
import { SimulatePanel } from './SimulatePanel'
import { WhyButton } from './Why'

const api = vi.hoisted(() => ({ simulate: vi.fn() }))
vi.mock('@/api/generated/bemaqui', () => ({
  simulateConfiguratorRevision: (...args: unknown[]) => api.simulate(...args),
  searchConfiguratorItems: vi.fn(async () => []),
  resolveConfiguratorItems: vi.fn(async () => [{ id: 'i1', code: 'A1', name: 'Perfil', unitCode: 'UN', isActive: true }]),
}))
vi.mock('@/components/ui/messages', () => ({ notifySuccess: vi.fn(), notifyError: vi.fn() }))

const question: QuestionDoc = {
  id: 'q1', key: 'largura', label: 'Largura', kind: 'Decimal', unitLabel: 'mm', isRequired: false, min: null, max: null, options: null, defaultValue: null, groupName: null, answeredBy: 'Sales',
  isCommercial: false, inSpecification: true, checkOnQuality: false, helpText: null,
}
const detail = { id: 'c1', code: 'PORTAO', name: 'Portão', description: null, responsibilityNotice: 'Aviso.', isActive: true, version: 1, createdAt: '2026-12-01T10:00:00Z', releasedRevisionId: null, draftRevisionId: 'rev1', canDelete: true, revisions: [] } as ConfiguratorDetail
const revision = {
  id: 'rev1', configuratorId: 'c1', revision: 0, status: 'Draft', isReadOnly: false, definitionHash: 'h', version: 1,
  definition: { schemaVersion: 1, questions: [question], constants: [], lines: [{ id: 'l1' }], scenarios: [] },
} as unknown as RevisionView

const view = (over: Partial<SimulationView> = {}): SimulationView => ({
  configuratorId: 'c1', revisionId: 'rev1', revision: 0, revisionStatus: 'Draft', engineVersion: 1, resultHash: 'x', steps: 3, product: null, specification: [], checks: [], lines: [], skipped: [],
  pendings: [], rulesWithError: 0, blocked: false, suggestions: [{ questionKey: 'largura', value: '1500', unit: 'mm' }], why: {}, comparison: null, ignoredAnswers: 0, ...over,
}) as SimulationView

const renderPanel = () => render(<SimulatePanel detail={detail} revision={revision} canEdit tablet={false} runs={null} onRuns={vi.fn()} caseRun={null} onCaseRun={vi.fn()} onAdopt={vi.fn()} onSaveScenarios={vi.fn(async () => null)} onGoRule={vi.fn()} onClose={vi.fn()} />)

describe('Simular (CFG-02b)', () => {
  beforeEach(() => { api.simulate.mockReset(); api.simulate.mockResolvedValue(view()) })
  afterEach(() => { vi.useRealTimers() })

  it('espera 400 ms depois da última tecla antes de recalcular, mostra o "Sugerido" e anuncia o resultado', async () => {
    renderPanel()
    await waitFor(() => expect(api.simulate).toHaveBeenCalledTimes(1))
    expect(await screen.findByText('Sugerido:')).toBeTruthy()
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('Resultado:'))

    vi.useFakeTimers()
    const field = screen.getByLabelText(/Largura/)
    fireEvent.change(field, { target: { value: '1' } })
    fireEvent.change(field, { target: { value: '12' } })
    fireEvent.change(field, { target: { value: '123' } })
    await act(async () => { await vi.advanceTimersByTimeAsync(399) })
    expect(api.simulate).toHaveBeenCalledTimes(1)
    await act(async () => { await vi.advanceTimersByTimeAsync(2) })
    expect(api.simulate).toHaveBeenCalledTimes(2)
    expect(api.simulate.mock.calls[1][2]).toEqual({ answers: { largura: 123 }, scenarioId: null })
  })
})

describe('"Por quê?" e diferença (CFG-02b)', () => {
  it('abre com o foco no título e devolve o foco ao botão ao fechar', async () => {
    const why = { 'calc:area': { id: 'calc:area', title: 'Área', phrase: 'largura x 2', formula: 'largura * 2', parts: [], lookups: [] } } as never
    render(<WhyButton why={why} ids={['calc:area']} />)
    const button = screen.getByRole('button', { name: 'Por quê?' })
    button.focus()
    fireEvent.click(button)
    const title = await screen.findByRole('heading', { name: /Por quê\? Área/ })
    await waitFor(() => expect(document.activeElement).toBe(title))
    fireEvent.click(screen.getByRole('button', { name: 'Fechar' }))
    await waitFor(() => expect(document.activeElement).toBe(button))
  })

  it('a tabela de diferença mostra a situação em texto, não só em cor', () => {
    const comparison = {
      status: 'Different', totalRows: 2, equalRows: 1, differentRows: 1, pendingRows: 0, unidentifiedPending: 0,
      rows: [
        { itemId: 'a', code: 'A1', name: 'Perfil', isActive: true, expected: 2, calculated: 2, difference: 0, situation: 'Equal' },
        { itemId: 'b', code: 'B2', name: 'Dobradiça', isActive: true, expected: 4, calculated: 3, difference: -1, situation: 'QuantityDifferent' },
      ],
    } as unknown as SimComparison
    render(<ComparisonTable comparison={comparison} />)
    expect(screen.getByText('1 de 2 linhas iguais')).toBeTruthy()
    expect(screen.getByText('Quantidade diferente')).toBeTruthy()
    expect(screen.getByText('Igual')).toBeTruthy()
  })
})
