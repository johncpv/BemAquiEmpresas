import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { PartnerAppDetail } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { CredentialsTab } from './CredentialsTab'
import { blockedReason, canGenerate, canRotate, contactMailto, MOVES, secretState, suggestClientId } from './partner-app-rules'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListPartnerAppCredentials: vi.fn(),
  generatePartnerAppCredential: vi.fn(),
}))

// Valor de teste, sem formato de segredo real.
const SECRET = 'valor-de-teste-que-nao-pode-ficar-no-cache'

const app = {
  id: 'a1', clientId: 'aplicativo-exemplo', name: 'Aplicativo Exemplo', description: '', hasLogo: false, technicalContactName: 'Contato', technicalContactEmail: 'contato@exemplo.com',
  technicalContactPhone: null, startUrl: 'https://exemplo.com/inicio', redirectUris: ['https://exemplo.com/retorno'], webhookUrl: '', requiresPairing: false,
  allowedScopes: ['finance.view'], eventTypes: [], status: 'Testing', statusReason: null, statusChangedAt: '2026-12-03T10:00:00Z', statusChangedBy: 'Admin', everPromoted: true,
  version: 7, nextStep: 'Certifying', problems: {}, hasLiveTestSecret: false, hasLiveProductionSecret: false, releasedTenants: 0, createdAt: '2026-12-03T09:00:00Z',
} as PartnerAppDetail

afterEach(() => vi.clearAllMocks())

describe('regras do aplicativo parceiro', () => {
  it('sugere o identificador a partir do nome, sem acento e com hífen', () => {
    expect(suggestClientId('Aplicativo Exemplo Ação')).toBe('aplicativo-exemplo-acao')
    expect(suggestClientId('  --Olá!!  ')).toBe('ola')
    expect(suggestClientId('x'.repeat(50))).toHaveLength(40)
  })

  it('segue a tabela de situações, credenciais e o que falta', () => {
    expect(MOVES.Draft.map((m) => m.verb)).toEqual(['Liberar para teste'])
    expect(MOVES.Certifying.find((m) => m.to === 'Draft')?.totp).toBe(true)
    expect(MOVES.Homologated[0]).toMatchObject({ to: 'Suspended', totp: true, reason: 'reason' })
    expect(canGenerate('Testing', 'test')).toBe(true)
    expect(canGenerate('Certifying', 'production')).toBe(false)
    expect(canGenerate('Homologated', 'production')).toBe(true)
    expect(canRotate('Draft')).toBe(false)
    expect(canRotate('Suspended')).toBe(true)
    expect(blockedReason({ status: 'Testing', hasLiveTestSecret: false, problems: {} })).toBe('Falta gerar a credencial de teste.')
    expect(blockedReason({ status: 'Draft', hasLiveTestSecret: false, problems: { name: 'x' } })).toBe('Falta completar o cadastro.')
    expect(secretState({ state: 'Revoked' }, String).label).toBe('Revogado')
    expect(contactMailto('contato@exemplo.com', 'Aplicativo Exemplo')).toBe('mailto:contato%40exemplo.com?subject=BemAqui%3A%20Aplicativo%20Exemplo')
  })
})

describe('Guarde o segredo agora', () => {
  it('mostra o segredo uma vez, só fecha com "Guardei o segredo" e não deixa o valor em cache nenhum', async () => {
    vi.mocked(api.useListPartnerAppCredentials).mockReturnValue({ isPending: false, isError: false, data: [] } as never)
    vi.mocked(api.generatePartnerAppCredential).mockResolvedValue({ clientId: app.clientId, environment: 'Test', secret: SECRET, previousValidUntil: null, applied: null })
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    renderWithRouter(() => (
      <QueryClientProvider client={client}><ThemeProvider><CredentialsTab app={app} /></ThemeProvider></QueryClientProvider>
    ))

    fireEvent.click(await screen.findByRole('button', { name: 'Gerar credencial de teste' }))
    fireEvent.change(screen.getByPlaceholderText('6 números'), { target: { value: '123456' } })
    fireEvent.click(screen.getAllByRole('button', { name: 'Gerar credencial de teste' }).at(-1)!)

    expect((await screen.findByTestId('partner-secret')).textContent).toBe(SECRET)
    expect(api.generatePartnerAppCredential).toHaveBeenCalledWith(app.clientId, 'test', { totpCode: '123456' })
    const close = screen.getByRole('button', { name: 'Fechar' })
    expect((close as HTMLButtonElement).disabled).toBe(true)
    fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' })
    expect(screen.queryByTestId('partner-secret')).not.toBeNull()

    fireEvent.click(screen.getByLabelText('Guardei o segredo'))
    fireEvent.click(close)
    await waitFor(() => expect(screen.queryByTestId('partner-secret')).toBeNull())

    const cached = JSON.stringify([
      client.getQueryCache().getAll().map((q) => q.state.data),
      client.getMutationCache().getAll().map((m) => [m.state.data, m.state.variables]),
    ])
    expect(cached).not.toContain(SECRET)
    expect(client.getMutationCache().getAll()).toHaveLength(0)
    expect(document.body.innerHTML).not.toContain(SECRET)
  })
})
