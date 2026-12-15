import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ProductionReleaseView } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { FiscalReleaseSection } from './FiscalReleaseSection'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetFiscalProductionRelease: vi.fn(),
}))

const view = (patch: Partial<ProductionReleaseView>): ProductionReleaseView => ({
  kind: 'fiscal', state: 'NotReleased', reason: null, notice: null, number: null, requestedAt: null, requestedByName: null, decidedAt: null, pendingSubjectName: null,
  checks: [
    { code: 'active', label: 'Integração com o Emissor Fiscal ativa', ok: true, detail: null },
    { code: 'settings_confirmed', label: 'Nenhum campo crítico "A confirmar com a contadora"', ok: false, detail: 'Confira com a contadora e marque como conferidos: CFOP padrão.' },
  ],
  ready: false, isOwner: true, canRequest: true, acknowledgement: 'A partir da liberação, as notas emitidas têm valor fiscal.', ...patch,
})

function renderSection(data: ProductionReleaseView, production = false, canEdit = true) {
  vi.mocked(api.useGetFiscalProductionRelease).mockReturnValue({ data, isPending: false, isError: false, isSuccess: true, refetch: vi.fn() } as never)
  const onTurnOn = vi.fn()
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  renderWithRouter(() => <QueryClientProvider client={client}><FiscalReleaseSection production={production} canEdit={canEdit} onTurnOn={onTurnOn} /></QueryClientProvider>)
  return onTurnOn
}

describe('Emissão com valor fiscal (LIB-02)', () => {
  it('mostra o que falta e só pede com tudo atendido', async () => {
    renderSection(view({}))
    expect(await screen.findByText('Nenhum campo crítico "A confirmar com a contadora"')).toBeTruthy()
    expect(screen.getByText('Confira com a contadora e marque como conferidos: CFOP padrão.')).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Pedir liberação da emissão com valor fiscal' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('liberada e em homologação: o próximo passo é ligar a emissão com valor fiscal', async () => {
    const onTurnOn = renderSection(view({ state: 'Released', number: 7 }))
    fireEvent.click(await screen.findByRole('button', { name: 'Ligar a emissão com valor fiscal' }))
    expect(onTurnOn).toHaveBeenCalledOnce()
    expect(screen.queryByRole('button', { name: 'Pedir liberação da emissão com valor fiscal' })).toBeNull()
  })

  it('liberada e já em produção, ou sem poder editar: sem o botão de ligar', async () => {
    renderSection(view({ state: 'Released' }), true)
    expect(await screen.findByText('As notas desta empresa têm valor fiscal.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Ligar a emissão com valor fiscal' })).toBeNull()
  })

  it('sem editar Configurações, avisa quem liga', async () => {
    renderSection(view({ state: 'Released' }), false, false)
    expect(await screen.findByText('Quem liga é quem edita Configurações.')).toBeTruthy()
  })
})
