import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ProductionReleaseView } from '@/api/generated/model'
import { isReleased, releaseState, requestStatus } from '@/lib/production-release'
import { renderWithRouter } from '@/test-utils'
import { BankReleaseSection } from './BankReleaseSection'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetBankProductionRelease: vi.fn(),
}))

const view = (patch: Partial<ProductionReleaseView>): ProductionReleaseView => ({
  kind: 'bank', state: 'NotReleased', reason: null, notice: null, number: null, requestedAt: null, requestedByName: null, decidedAt: null, pendingSubjectName: null,
  checks: [
    { code: 'production', label: 'Credencial salva em Produção', ok: true, detail: null },
    { code: 'billing_reviewed', label: 'Multa e juros conferidos em Configurações → Cobrança', ok: false, detail: 'Confira com a contadora e marque como conferidos: Multa.' },
  ],
  ready: false, isOwner: true, canRequest: true, acknowledgement: 'A partir da liberação, os boletos são cobrança de verdade.', ...patch,
})

function renderSection(data: ProductionReleaseView) {
  vi.mocked(api.useGetBankProductionRelease).mockReturnValue({ data, isPending: false, isError: false, isSuccess: true, refetch: vi.fn() } as never)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => <QueryClientProvider client={client}><BankReleaseSection bankAccountId="01938a4c-0000-7000-8000-000000000001" /></QueryClientProvider>)
}

describe('situação da liberação (LIB-01 CA 7)', () => {
  it('rótulos e tons', () => {
    expect(releaseState('Pending')).toEqual({ tone: 'info', label: 'Aguardando o BemAqui' })
    expect(releaseState('ReleasedWithoutRequest').label).toBe('Liberada (sem pedido registrado)')
    expect(releaseState('qualquer')).toEqual(releaseState('NotReleased'))
    expect(isReleased('ReleasedWithoutRequest')).toBe(true)
    expect(isReleased('Suspended')).toBe(false)
    expect(requestStatus('Suspended', true).label).toBe('Suspensão sem pedido')
  })
})

describe('bloco "Cobrança real" (LIB-01 CA 1, 2 e 7)', () => {
  it('mostra o que falta e só habilita o pedido com tudo atendido', async () => {
    renderSection(view({}))
    expect(await screen.findByText('Não liberada')).toBeTruthy()
    expect(screen.getByText('Confira com a contadora e marque como conferidos: Multa.')).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Pedir liberação da cobrança real' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('com tudo atendido, o Proprietário pode pedir', async () => {
    renderSection(view({ ready: true, checks: [{ code: 'production', label: 'Credencial salva em Produção', ok: true, detail: null }] }))
    expect(((await screen.findByRole('button', { name: 'Pedir liberação da cobrança real' })) as HTMLButtonElement).disabled).toBe(false)
  })

  it('quem não é Proprietário vê a situação, sem o botão', async () => {
    renderSection(view({ isOwner: false, canRequest: false }))
    expect(await screen.findByText('Quem pede a liberação é uma pessoa do grupo Proprietário.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Pedir liberação da cobrança real' })).toBeNull()
  })

  it('suspensa mostra o motivo e o pedido que caiu explica', async () => {
    renderSection(view({ state: 'Suspended', reason: 'Cobrança suspensa a pedido do financeiro', notice: 'O pedido nº 3 caiu porque a credencial, o certificado ou a configuração mudou depois dele. Confira e peça de novo.' }))
    expect(await screen.findByText('Suspensa')).toBeTruthy()
    expect(screen.getByText('Cobrança suspensa a pedido do financeiro')).toBeTruthy()
    expect(screen.getByRole('status').textContent).toContain('O pedido nº 3 caiu')
  })
})
