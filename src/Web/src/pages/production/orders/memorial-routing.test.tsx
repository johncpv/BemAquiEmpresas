import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { FabricationMemorialRoutingView } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { MemorialRoutingBanner } from './MemorialRoutingBanner'
import { changesText } from './memorial-routing'

const mocks = vi.hoisted(() => ({ perms: new Set<string>(), view: undefined as unknown }))

vi.mock('@/pages/use-can', () => ({ useCan: (perm: string) => mocks.perms.has(perm) }))
vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetFabricationMemorialRouting: () => ({ data: mocks.view, refetch: vi.fn() }),
}))

const view = (over: Partial<FabricationMemorialRoutingView> = {}): FabricationMemorialRoutingView => ({
  applied: true, label: 'CFG-2026-0001, rev. 2', removed: [{ code: 'M', name: 'Montagem' }], changed: [{ code: 'C', name: 'Corte', from: 2, to: 1.5 }],
  warnings: [], canApply: false, preview: null, ...over,
})

function render() {
  const client = new QueryClient()
  return renderWithRouter(() => <QueryClientProvider client={client}><MemorialRoutingBanner orderId="of1" version={3} onApplied={async () => undefined} /></QueryClientProvider>)
}

describe('faixa do roteiro pelo memorial (CFG-06 CA 8 e 9)', () => {
  afterEach(() => { cleanup(); mocks.perms.clear() })

  it('descreve o que saiu e as horas que mudaram', () => {
    expect(changesText([{ code: 'M', name: 'Montagem' }], [{ code: 'C', name: 'Corte', from: 2, to: 1.5 }])).toEqual(['Saíram: M · Montagem.', 'C · Corte: 2 h para 1,5 h.'])
  })

  it('mostra o memorial aplicado sem a ação para quem não edita', async () => {
    mocks.view = view()
    render()
    expect(await screen.findByText(/Etapas ajustadas pelo memorial CFG-2026-0001, rev. 2/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Aplicar o roteiro do memorial' })).toBeNull()
  })

  it('oferece "Aplicar o roteiro do memorial" na OS que ainda não recebeu o memorial', async () => {
    mocks.perms.add('production.edit')
    mocks.view = view({ applied: false, label: null, removed: [], changed: [], canApply: true,
      preview: { label: 'CFG-2026-0001, rev. 2', removed: [], changed: [], warnings: [], stepCount: 2, totalHours: 3.5 } })
    render()
    expect(await screen.findByRole('button', { name: 'Aplicar o roteiro do memorial' })).toBeTruthy()
  })

  it('não aparece sem memorial', () => {
    mocks.view = view({ applied: false, canApply: false })
    render()
    expect(screen.queryByRole('note')).toBeNull()
  })
})
