import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { MarketplaceAppRow } from '@/api/generated/model'
import { PlatformMarketplacesPage } from './PlatformMarketplacesPage'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListMarketplaceApps: vi.fn(),
  rotateMarketplaceAppSecret: vi.fn(),
  completeMarketplaceAppSecretRotation: vi.fn(),
  resumeMarketplaceApp: vi.fn(),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => <a href={to} className={className}>{children}</a>,
}))
vi.mock('@/shell/PageHeading',() => ({ PageHeading: ({ title, actions }: { title: string; actions?: React.ReactNode }) => <header><h1>{title}</h1>{actions}</header> }))

const row = (over: Partial<MarketplaceAppRow> = {}): MarketplaceAppRow => ({
  channel: 'test', channelName: 'Canal Teste', clientId: 'cliente-test', redirectUri: 'https://integracoes.bemaquiapp.com.br/oauth/test/callback', status: 'Active',
  pkceExceptionReason: null, secretConfigured: true, secretUpdatedAt: null, maxAccessLifetimeSeconds: null, maxRefreshLifetimeSeconds: null, connectorRegistered: true,
  connectorSupportsPkce: true, updatedAt: null, version: 1, ...over,
}) as MarketplaceAppRow

function renderPage(rows: MarketplaceAppRow[]) {
  vi.mocked(api.useListMarketplaceApps).mockReturnValue({ isPending: false, isError: false, data: rows, refetch: vi.fn() } as never)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><PlatformMarketplacesPage /></QueryClientProvider>)
}

afterEach(() => vi.clearAllMocks())

describe('aplicativo do canal na plataforma (MKT-00b2 CA 10 a 13)', () => {
  it('pausado mostra o motivo e "Retomar" pede o 2FA', async () => {
    vi.mocked(api.resumeMarketplaceApp).mockResolvedValue(undefined as never)
    renderPage([row({ pauseReason: 'muitas contas com erro', pausedAt: '2026-12-05T10:00:00Z' })])
    expect(screen.getByText('pausado: muitas contas com erro')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Retomar' }))
    const dialog = await screen.findByRole('dialog')
    const confirm = within(dialog).getByRole('button', { name: 'Retomar' }) as HTMLButtonElement
    expect(confirm.disabled).toBe(true)
    fireEvent.change(within(dialog).getByLabelText('Código do 2FA'), { target: { value: '123456' } })
    fireEvent.click(confirm)
    await waitFor(() => expect(api.resumeMarketplaceApp).toHaveBeenCalledWith('test', { totpCode: '123456' }))
  })

  it('"Trocar segredo" manda o segredo e o 2FA e nunca mostra o segredo; "Concluir a troca" só com troca em andamento', async () => {
    vi.mocked(api.rotateMarketplaceAppSecret).mockResolvedValue(undefined as never)
    const { unmount } = renderPage([row()])
    expect(screen.queryByRole('button', { name: 'Concluir a troca' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Trocar segredo' }))
    const dialog = await screen.findByRole('dialog')
    const secret = within(dialog).getByLabelText(/Segredo novo/) as HTMLInputElement
    expect(secret.type).toBe('password')
    fireEvent.change(secret, { target: { value: 'novo-segredo' } })
    fireEvent.change(within(dialog).getByLabelText('Código do 2FA'), { target: { value: '654321' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Trocar segredo' }))
    await waitFor(() => expect(api.rotateMarketplaceAppSecret).toHaveBeenCalledWith('test', { secret: 'novo-segredo', totpCode: '654321' }))
    unmount()

    renderPage([row({ previousSecretUntil: '2026-12-12T10:00:00Z' })])
    expect(screen.getByRole('button', { name: 'Concluir a troca' })).not.toBeNull()
    expect(document.body.textContent?.toLowerCase()).not.toContain('token')
  })
})
