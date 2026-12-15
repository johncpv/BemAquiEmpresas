import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { IntegrationCard, IntegrationOverview } from '@/api/generated/model'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { IntegrationsOverviewPage } from './IntegrationsOverviewPage'
import { EMPTY_TITLE, chipTone, stepTexts, stepsWithText, stripeClass } from './overview'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetIntegrationOverview: vi.fn(),
  useListHelp: vi.fn(),
}))

vi.mock('./IntegrationsNav', () => ({ IntegrationsNav: () => null }))

const card = (patch: Partial<IntegrationCard>): IntegrationCard => ({
  key: 'inter', module: 'finance', name: 'Banco Inter', detailsLink: '/app/configuracoes/integracoes/inter', helpKey: 'configuracoes-integracoes-inter', state: 'Ready',
  tone: 'Ok', label: 'Funcionando', nextStep: 'Cobrança real e aviso de pagamento funcionando.', summary: null, action: null, steps: [], items: [], stalls: [], ...patch,
})

const help = [{ key: 'configuracoes-integracoes-inter', title: 'Banco Inter', route: '/x', tab: null, isDefault: true, module: 'settings', feature: null,
  sections: [{ title: 'Passos na Central', body: '- Conta do Inter cadastrada.\n- Pedido ao banco.' }] }]

const navigation = { areas: [], all: [], tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} } as unknown as NavigationValue

function renderPage(state: { data?: IntegrationOverview; isPending?: boolean; isError?: boolean }) {
  vi.mocked(api.useGetIntegrationOverview).mockReturnValue({ data: state.data, isPending: !!state.isPending, isError: !!state.isError, error: null, refetch: vi.fn() } as never)
  vi.mocked(api.useListHelp).mockReturnValue({ data: help } as never)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => <QueryClientProvider client={client}><NavigationContext.Provider value={navigation}><IntegrationsOverviewPage /></NavigationContext.Provider></QueryClientProvider>)
}

describe('regras da Central (ITG-02)', () => {
  it('tom do chip e faixa lateral do crítico e do alerta', () => {
    expect(chipTone('Critical')).toBe('crit')
    expect(chipTone('NotStarted')).toBe('neutral')
    expect(stripeClass({ state: 'Ready', tone: 'Critical' })).toContain('border-l-crit')
    expect(stripeClass({ state: 'Failed', tone: 'Warning' })).toContain('border-l-warn')
    expect(stripeClass({ state: 'Locked', tone: 'NotStarted' })).toBe('')
  })

  it('texto dos passos vem da ajuda, na ordem; o de fora nunca aparece como feito', () => {
    expect(stepTexts(help[0])).toEqual(['Conta do Inter cadastrada.', 'Pedido ao banco.'])
    const steps = stepsWithText([{ code: 'account', origin: 'Data', done: true }, { code: 'bank_request', origin: 'Outside', done: null }, { code: 'test', origin: 'Data', done: null }], help[0])
    expect(steps.map((s) => [s.text, s.mark])).toEqual([['Conta do Inter cadastrada.', 'done'], ['Pedido ao banco.', 'outside'], ['test', 'na']])
  })
})

describe('Central de integrações (ITG-02 CA 1, 2, 5 e 6)', () => {
  it('carregando', async () => {
    renderPage({ isPending: true })
    expect(await screen.findByRole('status', { name: 'Carregando' })).toBeTruthy()
  })

  it('erro com tentar de novo', async () => {
    renderPage({ isError: true })
    expect(await screen.findByRole('button', { name: 'Tentar de novo' })).toBeTruthy()
  })

  it('vazio diz o que existe', async () => {
    renderPage({ data: { simulated: false, canAct: true, cards: [] } })
    expect(await screen.findByText(EMPTY_TITLE)).toBeTruthy()
  })

  it('cartão com chip, próximo passo, botão que leva à tela, cadeado e falha parcial', async () => {
    renderPage({
      data: {
        simulated: false, canAct: true, cards: [
          card({ tone: 'Warning', label: 'Certificado vence em 10 dias', nextStep: 'Troque as credenciais.', summary: '2 contas · 1 vencendo',
            action: { label: 'Trocar credenciais', link: '/app/configuracoes/integracoes/inter/abc?acao=trocar', ownerOnly: false, requestsRelease: false },
            items: [{ name: 'Inter Matriz', tone: 'Ok', label: 'Funcionando', detail: null, link: '/app/configuracoes/integracoes/inter/abc', steps: [] }] }),
          card({ key: 'events', name: 'Eventos recebidos', helpKey: 'configuracoes-integracoes-eventos', state: 'Failed', tone: 'Warning', label: 'Não foi possível carregar',
            nextStep: 'Não foi possível carregar a situação de Eventos recebidos. Tente de novo em instantes.' }),
          card({ key: 'fiscal', name: 'Emissor fiscal e certificado A1', state: 'Locked', tone: 'NotStarted', label: 'Não liberada', nextStep: 'Funcionalidade não liberada nessa versão do sistema.' }),
        ],
      },
    })
    expect(await screen.findByText('Certificado vence em 10 dias')).toBeTruthy()
    expect(screen.getByText('2 contas · 1 vencendo')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Trocar credenciais' }).getAttribute('href')).toContain('acao=trocar')
    expect(screen.getByText('Ver contas')).toBeTruthy()
    expect(screen.getByRole('alert').textContent).toContain('Eventos recebidos')
    expect(screen.getByText('Funcionalidade não liberada nessa versão do sistema.')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Saiba mais' })).toBeTruthy()
  })

  it('empresa de teste mostra "Simulado"; sem ação no cartão, só "Ver detalhes"', async () => {
    renderPage({ data: { simulated: true, canAct: false, cards: [card({ label: 'Simulado' })] } })
    expect((await screen.findAllByText('Simulado')).length).toBe(2)
    expect(screen.getByRole('link', { name: 'Ver detalhes' })).toBeTruthy()
    expect(screen.queryByRole('link', { name: 'Trocar credenciais' })).toBeNull()
  })
})
