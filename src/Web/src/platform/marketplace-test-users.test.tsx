import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { MarketplaceAppRow, MarketplaceTestUsersView } from '@/api/generated/model'
import { readTestUserReturn, suggestedKind } from './marketplace-test-user-rules'
import { TestUserReturnDialog, TestUsersDialog } from './MarketplaceTestUsers'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetMarketplaceTestUsers: vi.fn(),
  authorizeMarketplaceTestUser: vi.fn(),
  createMarketplaceTestUser: vi.fn(),
  removeMarketplaceTestUser: vi.fn(),
}))

const app = { channel: 'mercadolivre', channelName: 'Mercado Livre', status: 'Draft', connectorRegistered: true } as MarketplaceAppRow

const view = (over: Partial<MarketplaceTestUsersView> = {}): MarketplaceTestUsersView => ({
  channel: 'mercadolivre', channelName: 'Mercado Livre', supported: true, limit: 10, remaining: 10, appStatus: 'Testing', ownerId: null, canCreate: true, blockedReason: null, users: [], ...over,
}) as MarketplaceTestUsersView

function mockView(data: MarketplaceTestUsersView) {
  vi.mocked(api.useGetMarketplaceTestUsers).mockReturnValue({ isPending: false, isError: false, data, refetch: vi.fn() } as never)
}

function wrap(node: React.ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>)
}

afterEach(() => vi.clearAllMocks())

describe('usuário de teste do canal (MKT-000b1)', () => {
  it('lê a volta do canal: código e state, ou só o erro neutro; canal fora da forma é ignorado', () => {
    expect(readTestUserReturn('?channel=mercadolivre&code=TG-1&state=abc')).toEqual({ channel: 'mercadolivre', code: 'TG-1', state: 'abc' })
    expect(readTestUserReturn('?channel=mercadolivre&error=access_denied')).toEqual({ channel: 'mercadolivre', error: 'access_denied' })
    expect(readTestUserReturn('?channel=../x&code=1&state=2')).toBeNull()
    expect(readTestUserReturn('?channel=mercadolivre&code=1')).toBeNull()
    expect(readTestUserReturn('')).toBeNull()
  })

  it('sugere vendedor primeiro e comprador depois', () => {
    expect(suggestedKind([])).toBe('seller')
    expect(suggestedKind([{ id: '1', externalUserId: '1', nickname: 'A', kind: 'seller', createdAt: '2026-12-13T10:00:00Z', pending: false }])).toBe('buyer')
  })

  it('aplicativo em Rascunho mostra o motivo e não deixa começar; mostra quantos faltam', () => {
    mockView(view({ canCreate: false, blockedReason: 'O aplicativo do Mercado Livre está em Rascunho.', remaining: 8,
      users: [{ id: '1', externalUserId: '120506781', nickname: 'TESTE0548', kind: 'seller', createdAt: '2026-12-13T10:00:00Z', pending: false }] }))
    wrap(<TestUsersDialog row={app} />)
    fireEvent.click(screen.getByRole('button', { name: 'Usuários de teste' }))
    expect(screen.getByText(/Rascunho/)).not.toBeNull()
    expect((screen.getByRole('button', { name: 'Criar usuário de teste' }) as HTMLButtonElement).disabled).toBe(true)
    expect(document.body.textContent).toContain('Faltam 8 de 10')
    expect(screen.getByText('TESTE0548')).not.toBeNull()
    expect(screen.getByText('Vendedor')).not.toBeNull()
  })

  it('mostra a conta dona registrada e a reserva em criação', () => {
    mockView(view({ ownerId: '99887766',
      users: [{ id: '2', externalUserId: null, nickname: null, kind: 'buyer', createdAt: '2026-12-13T10:00:00Z', pending: true }] }))
    wrap(<TestUsersDialog row={app} />)
    fireEvent.click(screen.getByRole('button', { name: 'Usuários de teste' }))
    expect(document.body.textContent).toContain('Conta dona do aplicativo: 99887766')
    expect(screen.getByRole('button', { name: 'Trocar conta dona' })).not.toBeNull()
    expect(screen.getByText('Em criação')).not.toBeNull()
  })

  it('conector sem a capacidade diz que o canal não cria', () => {
    mockView(view({ supported: false, canCreate: false, limit: 0, remaining: 0 }))
    wrap(<TestUsersDialog row={app} />)
    fireEvent.click(screen.getByRole('button', { name: 'Usuários de teste' }))
    expect(screen.getByText('O Mercado Livre não cria usuário de teste pelo BemAqui.')).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Criar usuário de teste' })).toBeNull()
  })

  it('na volta, pede o tipo e o 2FA e mostra apelido e senha uma única vez, com Copiar e o aviso', async () => {
    mockView(view())
    vi.mocked(api.createMarketplaceTestUser).mockResolvedValue({
      id: 'x', externalUserId: '120506781', nickname: 'TESTE0548', password: 'senha-de-teste', kind: 'seller', ownerId: '99887766', remaining: 9, warning: null,
    } as never)
    const onClose = vi.fn()
    wrap(<TestUserReturnDialog back={{ channel: 'mercadolivre', code: 'TG-1', state: 'abc' }} channelName="Mercado Livre" onClose={onClose} />)
    const create = screen.getByRole('button', { name: 'Criar usuário de teste' }) as HTMLButtonElement
    expect(create.disabled).toBe(true)
    expect((screen.getByLabelText('Vendedor') as HTMLInputElement).checked).toBe(true)
    fireEvent.change(screen.getByLabelText('Código do 2FA'), { target: { value: '123456' } })
    fireEvent.click(create)
    await waitFor(() => expect(api.createMarketplaceTestUser).toHaveBeenCalledWith('mercadolivre', { code: 'TG-1', state: 'abc', kind: 'seller', totpCode: '123456' }))

    expect(await screen.findByText('Guarde agora; não aparece de novo')).not.toBeNull()
    expect(screen.getByText('senha-de-teste')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Copiar senha' })).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Copiar apelido' })).not.toBeNull()
    expect(document.body.textContent).toContain('crie um comprador')
    expect(document.body.textContent).toContain('A conta 99887766 autorizou.')
    const done = screen.getByRole('button', { name: 'Concluir' }) as HTMLButtonElement
    expect(done.disabled).toBe(true)
    fireEvent.click(screen.getByLabelText('Guardei a senha'))
    fireEvent.click(done)
    expect(onClose).toHaveBeenCalled()
  })

  it('volta com erro do canal: nada criado, sem chamar a API', () => {
    mockView(view())
    wrap(<TestUserReturnDialog back={{ channel: 'mercadolivre', error: 'access_denied' }} channelName="Mercado Livre" onClose={vi.fn()} />)
    expect(document.body.textContent).toContain('A autorização foi recusada no Mercado Livre. Nada foi criado.')
    expect(api.createMarketplaceTestUser).not.toHaveBeenCalled()
  })
})
