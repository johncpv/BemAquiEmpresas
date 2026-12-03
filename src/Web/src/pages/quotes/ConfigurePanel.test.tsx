import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { QuoteConfigResult } from '@/api/generated/model'
import { ConfigurePanel } from './ConfigurePanel'

const api = vi.hoisted(() => ({ list: vi.fn(), form: vi.fn(), calculate: vi.fn(), apply: vi.fn() }))
vi.mock('@/api/generated/bemaqui', () => ({
  listQuoteConfigurators: (...a: unknown[]) => api.list(...a),
  getQuoteConfiguratorForm: (...a: unknown[]) => api.form(...a),
  calculateQuoteConfiguration: (...a: unknown[]) => api.calculate(...a),
  applyQuoteConfiguration: (...a: unknown[]) => api.apply(...a),
}))

const result = (over: Partial<QuoteConfigResult> = {}): QuoteConfigResult => ({
  configuratorId: 'c1', productItemId: 'p1', productCode: 'PORT', productName: 'Portão sob medida', dependsOnEngineering: false, blocked: false, hasPending: false, problems: [],
  specification: [{ label: 'Largura', value: '1000', unit: 'mm', estimated: false }], estimatedCount: 0, description: 'Portão sob medida 1000 mm', suggestedUnitPrice: 1500, priceMessage: null,
  materialCount: 0, materials: null, unitCost: null, marginPct: null, anyNoCost: false, ...over,
}) as QuoteConfigResult

const renderPanel = () => render(
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <ConfigurePanel quoteId="q1" version={3} open onOpenChange={vi.fn()} onApplied={vi.fn(async () => undefined)} />
  </QueryClientProvider>,
)

describe('Configurar no orçamento (CFG-03b)', () => {
  beforeEach(() => {
    Object.values(api).forEach((m) => m.mockReset())
    api.list.mockResolvedValue([{ id: 'c1', code: 'PORT', name: 'Portão' }])
    api.form.mockResolvedValue({ id: 'c1', code: 'PORT', name: 'Portão', revision: 1, questions: [
      { key: 'largura', label: 'Largura', kind: 'Decimal', unit: 'mm', required: true, min: 500, max: 6000, options: [], defaultValue: '1000', group: null, answeredByEngineering: false, helpText: null },
      { key: 'altura', label: 'Altura', kind: 'Decimal', unit: 'mm', required: false, min: null, max: null, options: [], defaultValue: '2100', group: null, answeredByEngineering: true, helpText: null },
    ] })
  })

  it('passo 1 mostra só as perguntas do Comercial abertas e calcula sem aplicar', async () => {
    api.calculate.mockResolvedValue(result())
    renderPanel()
    expect(await screen.findByLabelText(/Largura/)).toBeTruthy()
    expect(screen.getByText(/Dados que a Engenharia confirma/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Calcular' }))
    expect(await screen.findByText('Sugestão a validar')).toBeTruthy()
    expect(api.calculate).toHaveBeenCalledWith('q1', { configuratorId: 'c1', itemId: null, answers: { largura: 1000 } })
    expect(api.apply).not.toHaveBeenCalled()
    // Sem custo, sem lista de materiais.
    expect(screen.queryByText(/Lista de materiais/)).toBeNull()
  })

  it('resultado bloqueado mostra "Não pode seguir" e não deixa avançar', async () => {
    api.calculate.mockResolvedValue(result({ blocked: true, problems: [{ kind: 'block', message: 'A largura passa de 5500.' }] }))
    renderPanel()
    await screen.findByLabelText(/Largura/)
    fireEvent.click(screen.getByRole('button', { name: 'Calcular' }))
    expect(await screen.findByText('Não pode seguir')).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Revisar o que vai mudar' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('erro ao calcular mostra a mensagem e deixa tentar de novo; aplicar só no passo 3', async () => {
    api.calculate.mockRejectedValueOnce(new Error('falhou')).mockResolvedValue(result())
    api.apply.mockResolvedValue({})
    renderPanel()
    await screen.findByLabelText(/Largura/)
    fireEvent.click(screen.getByRole('button', { name: 'Calcular' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Não deu para calcular agora')
    fireEvent.click(screen.getByRole('button', { name: 'Calcular' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Revisar o que vai mudar' }))
    expect(await screen.findByText('O que vai mudar no item')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Aplicar ao item' }))
    await waitFor(() => expect(api.apply).toHaveBeenCalledTimes(1))
    expect(api.apply.mock.calls[0][1]).toMatchObject({ configuratorId: 'c1', version: 3, productItemId: null, confirmProductOverride: false })
  })

  it('sem configurador pronto mostra o vazio com a orientação', async () => {
    api.list.mockResolvedValue([])
    renderPanel()
    expect(await screen.findByText('Nenhum configurador pronto para orçar.')).toBeTruthy()
  })
})
