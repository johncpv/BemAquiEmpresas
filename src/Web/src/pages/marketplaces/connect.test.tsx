import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ChannelsStartPage } from './ChannelsStartPage'
import { ConnectAccountPanel } from './ConnectAccountPanel'
import { ConnectReturnPage } from './ConnectReturnPage'
import { CHANNEL_ERROR, DENIED, navigation, readReturn, returnProblem } from './connect'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useListConnectChannels: vi.fn(),
  startChannelConnection: vi.fn(),
  completeChannelConnection: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, hidden: false, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})

async function renderPage(ui: () => ReactNode, nav: NavigationValue = navigationOf(['view', 'create'])) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider>
        <NavigationContext.Provider value={nav}>{ui()}</NavigationContext.Provider>
      </ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never
const problem = (status: number, code: string, detail: string, extra: Record<string, unknown> = {}) => new ApiError(status, { code, detail, ...extra })

afterEach(() => {
  vi.clearAllMocks()
  window.history.replaceState(null, '', '/')
})

describe('Conectar conta (MKT-00b1 CA 20)', () => {
  it('passo 1: canal não liberado com cadeado e a mensagem padrão; aplicativo não aprovado explica; o liberado segue ao passo 2', async () => {
    vi.mocked(api.useListConnectChannels).mockReturnValue(query([
      { channel: 'test', name: 'Canal Teste', released: true, available: true },
      { channel: 'off', name: 'Canal Fechado', released: false, available: false },
      { channel: 'wait', name: 'Canal Espera', released: true, available: false },
    ]))
    await renderPage(() => <div><ConnectAccountPanel open onOpenChange={() => undefined} /></div>)
    expect(screen.getByText('Funcionalidade não liberada nessa versão do sistema.')).not.toBeNull()
    expect(screen.getByText('O Canal Espera ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu.')).not.toBeNull()
    expect(screen.getAllByRole('button', { name: 'Escolher' })).toHaveLength(1)

    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))
    expect(screen.getByText(/Você será levado ao Canal Teste para autorizar. Nada é alterado nos seus anúncios./)).not.toBeNull()
    expect(screen.getByText('Enviar estoque e preço só depois que você ligar cada chave.')).not.toBeNull()
    fireEvent.click(screen.getByLabelText('Não sei'))
    expect(screen.getByText('Desligue lá antes de ligar aqui.')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Ir para o Canal Teste' })).not.toBeNull()
  })

  it('"Ir para o canal" leva à URL de autorização; erro mostra o texto da tela, sem detalhe do canal', async () => {
    vi.mocked(api.useListConnectChannels).mockReturnValue(query([{ channel: 'test', name: 'Canal Teste', released: true, available: true }]))
    const assign = vi.spyOn(navigation, 'assign').mockImplementation(() => undefined)
    vi.mocked(api.startChannelConnection).mockResolvedValueOnce({ authorizationUrl: 'https://autorizacao.canal-teste.example/a?state=x', expiresAt: '2026-12-04T12:10:00Z' })
    await renderPage(() => <div><ConnectAccountPanel open onOpenChange={() => undefined} /></div>)
    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))
    fireEvent.click(screen.getByRole('button', { name: 'Ir para o Canal Teste' }))
    await waitFor(() => expect(assign).toHaveBeenCalledWith('https://autorizacao.canal-teste.example/a?state=x'))
    expect(api.startChannelConnection).toHaveBeenCalledWith({ channel: 'test' })
    expect(screen.getByRole('button', { name: 'Abrindo…' })).not.toBeNull()
    cleanup()
    await renderPage(() => <div><ConnectAccountPanel open onOpenChange={() => undefined} /></div>)
    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))

    vi.mocked(api.startChannelConnection).mockRejectedValueOnce(problem(409, 'channel_app_unavailable', 'O Canal Teste ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu.'))
    fireEvent.click(screen.getByRole('button', { name: 'Ir para o Canal Teste' }))
    expect((await screen.findByRole('alert')).textContent).toContain('não é um erro seu')
  })
})

describe('volta do canal (MKT-00b1 CA 13, 16 e 21)', () => {
  it('conclui uma vez, limpa code e state do endereço e confirma "Conta conectada: {Canal} — {apelido}" com o próximo passo', async () => {
    window.history.replaceState(null, '', '/app/canais/contas/retorno?channel=test&code=CODIGO-SECRETO&state=STATE-SECRETO')
    vi.mocked(api.completeChannelConnection).mockResolvedValue({ accountId: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste' })
    await renderPage(() => <ConnectReturnPage />)
    expect(await screen.findByText('Conta conectada: Canal Teste — Loja Teste')).not.toBeNull()
    expect(api.completeChannelConnection).toHaveBeenCalledTimes(1)
    expect(api.completeChannelConnection).toHaveBeenCalledWith({ channel: 'test', code: 'CODIGO-SECRETO', state: 'STATE-SECRETO' })
    expect(window.location.search).toBe('')
    expect(window.location.href).not.toContain('SECRETO')
    expect(screen.getByRole('link', { name: 'Importar anúncios' }).getAttribute('href')).toContain('/app/canais/anuncios')
    expect(screen.getByRole('link', { name: 'Definir o local de estoque' })).not.toBeNull()
    expect(document.body.textContent).not.toContain('SECRETO')
  })

  it('reautorizada (MKT-00b2 CA 16): confirma "Conta reautorizada" e abre a conta', async () => {
    window.history.replaceState(null, '', '/app/canais/contas/retorno?channel=test&code=C&state=S')
    vi.mocked(api.completeChannelConnection).mockResolvedValue({ accountId: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', reauthorized: true })
    await renderPage(() => <ConnectReturnPage />)
    expect(await screen.findByText('Conta reautorizada: Canal Teste — Loja Teste')).not.toBeNull()
    expect(screen.getByRole('link', { name: 'Abrir a conta' })).not.toBeNull()
  })

  it('reautorizar com outra conta do canal: o texto do servidor e voltar às contas', () => {
    const shown = returnProblem(new ApiError(409, { code: 'other_seller_account', detail: 'Esta é outra conta do canal. Reautorize com a conta Loja.' }))
    expect(shown.message).toBe('Esta é outra conta do canal. Reautorize com a conta Loja.')
    expect(shown.actions).toEqual(['back'])
  })

  it('a pessoa recusou no canal: nada é chamado e a tela oferece tentar de novo', async () => {
    window.history.replaceState(null, '', '/app/canais/contas/retorno?channel=test&error=access_denied&state=x')
    await renderPage(() => <ConnectReturnPage />)
    expect(await screen.findByText(DENIED)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Tentar de novo' })).not.toBeNull()
    expect(api.completeChannelConnection).not.toHaveBeenCalled()
  })

  it('cada erro da tabela tem o texto e a ação previstos', async () => {
    const cases: [ApiError, string[]][] = [
      [problem(400, 'invalid_state', 'O link expirou. Por segurança ele vale por poucos minutos. Comece de novo.'), ['Começar de novo']],
      [problem(400, 'invalid_state', 'Conclua a conexão no mesmo navegador em que começou.', { browser: true }), ['Começar de novo']],
      [problem(409, 'seller_in_other_company', 'Esta conta do Canal Teste já está conectada a outra empresa no BemAqui.'), ['Usar outra conta']],
      [problem(409, 'account_already_connected', 'Esta conta já está conectada.', { accountId: 'acc-9' }), ['Abrir a conta']],
      [problem(409, 'channel_app_refused', 'O Canal Teste não está aceitando o BemAqui agora.'), ['Voltar às contas']],
      [problem(409, 'platform_host_missing', 'A conexão de contas é feita pelo endereço da sua empresa no domínio do BemAqui.'), ['Voltar às contas']],
      [problem(409, 'not_account_owner', 'Entre no Canal Teste com o usuário principal da conta de vendedor e tente de novo.'), ['Tentar de novo']],
      [problem(503, 'channel_unavailable', 'O Canal Teste não respondeu. Tente em alguns minutos.'), ['Tentar de novo']],
      [problem(409, 'seller_not_supported', 'Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil.'), ['Usar outra conta']],
    ]
    for (const [error, labels] of cases) {
      const shown = returnProblem(error)
      expect(shown.message).toBe(error.message)
      expect(shown.actions.map((a) => ({ restart: 'Começar de novo', retry: 'Tentar de novo', 'open-account': 'Abrir a conta', 'other-account': 'Usar outra conta', back: 'Voltar às contas' })[a])).toEqual(labels)
    }
    expect(returnProblem(problem(409, 'account_already_connected', 'x', { accountId: 'acc-9' })).accountId).toBe('acc-9')
    expect(returnProblem(new Error('token=abc')).message).not.toContain('token')
    expect(returnProblem(new ApiError(500, { code: 'desconhecido', detail: 'resposta bruta do canal' })).message).not.toContain('bruta')

    window.history.replaceState(null, '', '/app/canais/contas/retorno?channel=test&code=c&state=s')
    vi.mocked(api.completeChannelConnection).mockRejectedValue(cases[2][0])
    await renderPage(() => <ConnectReturnPage />)
    expect((await screen.findByRole('alert')).textContent).toContain('outra empresa')
  })

  it('lê a volta e recusa parâmetro gigante', () => {
    expect(readReturn('?channel=test&code=a&state=b')).toEqual({ channel: 'test', code: 'a', state: 'b', denied: false })
    expect(readReturn('?code=' + 'a'.repeat(3000)).code).toBeUndefined()
  })
})

describe('Primeiros passos (MKT-00b1 CA 21)', () => {
  it('nasce com o passo 1 em destaque e os demais cinzas', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    vi.mocked(api.useListConnectChannels).mockReturnValue(query([]))
    await renderPage(() => <ChannelsStartPage />)
    expect(screen.getByText('1 Conectar a conta')).not.toBeNull()
    expect(screen.getAllByText('Depois de conectar.')).toHaveLength(4)
    expect(screen.getByRole('button', { name: 'Conectar conta' })).not.toBeNull()
  })

  it('sem marketplaces.create não há botão; erro e carregando têm estado', async () => {
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([]))
    await renderPage(() => <ChannelsStartPage />, navigationOf(['view']))
    expect(screen.queryByRole('button', { name: 'Conectar conta' })).toBeNull()
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query(undefined, { isError: true }))
    await renderPage(() => <ChannelsStartPage />)
    expect(screen.getByText('Não foi possível carregar os primeiros passos.')).not.toBeNull()
  })
})

describe('Mercado Livre no Conectar conta (MKT-01a CA 10 e 13)', () => {
  it('o cartão do canal diz para onde a pessoa vai e o botão leva o nome do canal', async () => {
    vi.mocked(api.useListConnectChannels).mockReturnValue(query([{ channel: 'mercadolivre', name: 'Mercado Livre', released: true, available: true }]))
    await renderPage(() => <div><ConnectAccountPanel open onOpenChange={() => undefined} /></div>)
    expect(screen.getByText('Você será levado ao Mercado Livre para autorizar. Nada é alterado nos seus anúncios.')).not.toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))
    expect(screen.getByRole('button', { name: 'Ir para o Mercado Livre' })).not.toBeNull()
    expect(document.body.textContent?.toLowerCase()).not.toContain('token')
  })

  it('canal liberado mas com o módulo do canal desligado: cadeado e a mensagem padrão, sem botão', async () => {
    vi.mocked(api.useListConnectChannels).mockReturnValue(query([{ channel: 'mercadolivre', name: 'Mercado Livre', released: false, available: false }]))
    await renderPage(() => <div><ConnectAccountPanel open onOpenChange={() => undefined} /></div>)
    expect(screen.getByText('Funcionalidade não liberada nessa versão do sistema.')).not.toBeNull()
    expect(screen.queryByRole('button', { name: 'Escolher' })).toBeNull()
  })

  it('volta com erro do canal que não é recusa: orienta a entrar com o usuário principal', async () => {
    window.history.replaceState(null, '', '/app/canais/contas/retorno?channel=mercadolivre&error=channel_error')
    await renderPage(() => <ConnectReturnPage />)
    expect(await screen.findByText(CHANNEL_ERROR)).not.toBeNull()
    expect(api.completeChannelConnection).not.toHaveBeenCalled()
  })
})
