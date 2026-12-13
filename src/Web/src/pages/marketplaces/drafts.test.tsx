import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, ListingDraftDto, ListingDraftIssueDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { DraftsView } from './DraftsView'
import { DRAFT_DICAS, EMPTY_DRAFTS_TITLE, issuesBySection, issuesLabel, issueTarget, readConflict } from './drafts'
import { ListingDraftNewPage } from './ListingDraftNewPage'
import { ListingDraftPage } from './ListingDraftPage'
import { ProductChannelHint } from './ProductChannelHint'

const search = vi.hoisted(() => ({ value: {} as Record<string, string> }))

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelAccounts: vi.fn(),
  useListChannelListingDrafts: vi.fn(),
  useGetChannelListingDraft: vi.fn(),
  useGetProductChannelLinks: vi.fn(),
  createChannelListingDraft: vi.fn(),
  saveChannelListingDraft: vi.fn(),
  deleteChannelListingDraft: vi.fn(),
  reopenChannelListingDraft: vi.fn(),
  closeChannelListingDraft: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useSearch: () => search.value,
  useParams: () => ({ id: 'd-1' }),
  useNavigate: () => vi.fn(),
}))

const account = (over: Partial<ChannelAccountSummary> = {}): ChannelAccountSummary => ({
  id: 'acc-1', channel: 'test', channelName: 'Canal Teste', name: 'Loja Teste', sellerId: 'S1', status: 'Connected', statusReason: null, channelReleased: true,
  connectedAt: '2026-12-01T12:00:00Z', canPublish: true, ...over,
})
const issue = (over: Partial<ListingDraftIssueDto> = {}): ListingDraftIssueDto => ({
  field: 'price', section: 'preview', code: 'price_missing', message: 'O produto não tem preço na tabela da conta.', action: 'open_price_list', actionLabel: 'Abrir a tabela de preço', ...over,
})
const draft = (over: Partial<ListingDraftDto> = {}): ListingDraftDto => ({
  id: 'd-1', accountId: 'acc-1', accountName: 'Loja Teste', channelName: 'Canal Teste', status: 'Draft', statusLabel: 'Rascunho', title: 'Mesa de jantar', groupName: null,
  condition: 'New', warrantyMonths: 12, manufacturingDays: 5, sku: 'P-001', description: 'Mesa de madeira.', listingType: null, categoryId: null, editable: true, canDelete: true,
  version: 1, createdAt: '2026-12-13T12:00:00Z', updatedAt: '2026-12-13T12:00:00Z',
  product: { id: 'p-1', code: 'P-001', name: 'Mesa de jantar', isActive: true, isKit: false, brand: null, brandNone: false, package: null },
  profile: { variationShape: 'InListing', channelAssignsTitle: false, maxTitleLength: 60, readAt: '2026-12-13T12:00:00Z', stale: false },
  issues: [issue()], nextStep: 'Escolher a categoria', ...over,
})

const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation([{ code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' }] as PermissionModule[], true),
  tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

async function render(ui: () => ReactNode, actions = ['view', 'edit']) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={navigationOf(actions)}>{ui()}</NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

afterEach(() => { vi.clearAllMocks(); search.value = {} })

describe('regras de tela da ficha (MKT-06a)', () => {
  it('conta as pendências em português e por seção', () => {
    expect(issuesLabel(0)).toBe('Nenhuma pendência')
    expect(issuesLabel(1)).toBe('1 pendência')
    expect(issuesLabel(2)).toBe('2 pendências')
    const grouped = issuesBySection([issue({ section: 'product', field: 'title' }), issue(), issue({ section: 'desconhecida' })])
    expect(grouped.product).toHaveLength(2)
    expect(grouped.preview).toHaveLength(1)
  })

  it('a ação da pendência leva ao campo da ficha ou à tela certa', () => {
    expect(issueTarget(issue({ action: 'edit_title', field: 'title' }), 'p-1', 'acc-1')).toEqual({ kind: 'field', field: 'title' })
    expect(issueTarget(issue({ action: 'open_product' }), 'p-1', 'acc-1')).toEqual({ kind: 'route', to: '/app/catalogo/produtos/p-1' })
    expect(issueTarget(issue({ action: 'open_stock' }), 'p-1', 'acc-1')).toMatchObject({ to: '/app/canais/contas/acc-1', search: { aba: 'parametros' } })
  })

  it('lê os três conflitos da criação e ignora outros erros (CA 4 e 5)', () => {
    expect(readConflict(new ApiError(409, { code: 'draft_exists', detail: 'Já existe', draftId: 'd-9' }))).toEqual({ kind: 'exists', draftId: 'd-9', message: 'Já existe' })
    expect(readConflict(new ApiError(409, { code: 'other_type_exists', detail: 'Outro tipo', draftId: 'd-9', listingType: 'classic' }))).toMatchObject({ kind: 'otherType', listingType: 'classic' })
    expect(readConflict(new ApiError(409, { code: 'already_linked', detail: 'Este produto já tem anúncio nesta conta: Mesa (vinculado)', listingId: 'l-1' }))).toMatchObject({ kind: 'linked', listingId: 'l-1' })
    expect(readConflict(new ApiError(422, { code: 'product_inactive' }))).toBeNull()
    expect(readConflict(new Error('x'))).toBeNull()
  })
})

describe('aba A publicar (CA 15)', () => {
  it('vazia, convida a escolher um produto', async () => {
    vi.mocked(api.useListChannelListingDrafts).mockReturnValue(query([]))
    await render(() => <DraftsView accountId="acc-1" />)
    expect(screen.getByText(EMPTY_DRAFTS_TITLE)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Escolher produto' })).toBeTruthy()
  })

  it('lista as fichas com a situação e as pendências', async () => {
    vi.mocked(api.useListChannelListingDrafts).mockReturnValue(query([{
      id: 'd-1', accountId: 'acc-1', productId: 'p-1', productCode: 'P-001', productName: 'Mesa de jantar', title: 'Mesa de jantar', listingType: null, status: 'Draft',
      statusLabel: 'Rascunho', issueCount: 2, updatedAt: '2026-12-13T12:00:00Z',
    }]))
    await render(() => <DraftsView accountId="acc-1" />)
    expect(screen.getByRole('link', { name: 'Mesa de jantar' })).toBeTruthy()
    expect(screen.getByText('Rascunho')).toBeTruthy()
    expect(screen.getByText('2 pendências')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Novo anúncio' })).toBeTruthy()
  })

  it('com erro, diz o que houve e oferece tentar de novo', async () => {
    vi.mocked(api.useListChannelListingDrafts).mockReturnValue(query(undefined, { isError: true }))
    await render(() => <DraftsView accountId="acc-1" />)
    expect(screen.getByText('Não foi possível carregar os anúncios a publicar.')).toBeTruthy()
  })
})

describe('Ficha do anúncio (CA 7, 10 e 15)', () => {
  it('mostra as seções, o que falta e o próximo passo', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    await render(() => <ListingDraftPage />)
    for (const label of ['Produto', 'Categoria e ficha técnica', 'Fotos e descrição', 'Tipo de anúncio e condições', 'Prévia']) expect(screen.getByRole('heading', { name: label })).toBeTruthy()
    expect(screen.getByText('O que falta para publicar')).toBeTruthy()
    expect(screen.getByText('O produto não tem preço na tabela da conta.')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Abrir a tabela de preço' })).toBeTruthy()
    expect(screen.getByText(/Escolher a categoria/)).toBeTruthy()
    expect(screen.getByLabelText('Título')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Salvar ficha' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Excluir rascunho' })).toBeTruthy()
  })

  it('quando o canal monta o título, o campo vira "Nome do grupo" com a dica', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft({ groupName: 'Mesa', profile: { variationShape: 'ListingPerVariation', channelAssignsTitle: true, maxTitleLength: null, readAt: '2026-12-13T12:00:00Z', stale: false } })))
    const { container } = await render(() => <ListingDraftPage />)
    expect(screen.queryByLabelText('Título')).toBeNull()
    expect(container.textContent).toContain('Nome do grupo')
    expect(screen.getAllByRole('button', { name: /Nome do grupo/ }).length).toBeGreaterThan(0)
    expect(DRAFT_DICAS.nomeDoGrupo).toBe('O canal monta o título a partir do nome do grupo e da ficha técnica')
  })

  it('salva com a versão lida e sem preço nem quantidade', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.saveChannelListingDraft).mockResolvedValue(draft() as never)
    await render(() => <ListingDraftPage />)
    fireEvent.change(screen.getByLabelText('Título'), { target: { value: 'Mesa de jantar 6 lugares' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar ficha' }))
    await waitFor(() => expect(api.saveChannelListingDraft).toHaveBeenCalled())
    const body = vi.mocked(api.saveChannelListingDraft).mock.calls[0][2] as unknown as Record<string, unknown>
    expect(body).toMatchObject({ title: 'Mesa de jantar 6 lugares', version: 1, warrantyMonths: 12 })
    expect(body).not.toHaveProperty('price')
    expect(body).not.toHaveProperty('quantity')
  })

  it('só leitura sem marketplaces.edit', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    await render(() => <ListingDraftPage />, ['view'])
    expect(screen.queryByRole('button', { name: 'Salvar ficha' })).toBeNull()
    expect((screen.getByLabelText('Título') as HTMLInputElement).disabled).toBe(true)
  })

  it('com erro, "Não foi possível carregar a ficha" e "Tentar de novo"', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(undefined, { isError: true, error: new ApiError(500, {}) }))
    await render(() => <ListingDraftPage />)
    expect(screen.getByText('Não foi possível carregar a ficha')).toBeTruthy()
    expect(screen.getByRole('button', { name: /Tentar de novo/ })).toBeTruthy()
  })
})

describe('Novo anúncio (CA 3 a 5)', () => {
  it('produto já vinculado: avisa com "Ver anúncio" e "Publicar outro mesmo assim"', async () => {
    search.value = { produto: 'p-1' }
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    vi.mocked(api.createChannelListingDraft).mockRejectedValueOnce(new ApiError(409, { code: 'already_linked', detail: 'Este produto já tem anúncio nesta conta: Mesa (vinculado)', listingId: 'l-1' }))
    await render(() => <ListingDraftNewPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Criar a ficha' }))
    await waitFor(() => expect(screen.getByText('Este produto já tem anúncio nesta conta: Mesa (vinculado)')).toBeTruthy())
    expect(screen.getByRole('link', { name: 'Ver anúncio' })).toBeTruthy()
    vi.mocked(api.createChannelListingDraft).mockResolvedValueOnce(draft() as never)
    fireEvent.click(screen.getByRole('button', { name: 'Publicar outro mesmo assim' }))
    await waitFor(() => expect(api.createChannelListingDraft).toHaveBeenCalledTimes(2))
    expect(vi.mocked(api.createChannelListingDraft).mock.calls[1][1]).toMatchObject({ productId: 'p-1', confirmDespiteLinked: true })
  })

  it('ficha que já existe: oferece abrir a existente', async () => {
    search.value = { produto: 'p-1' }
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    vi.mocked(api.createChannelListingDraft).mockRejectedValueOnce(new ApiError(409, { code: 'draft_exists', detail: 'Já existe uma ficha deste produto nesta conta.', draftId: 'd-9' }))
    await render(() => <ListingDraftNewPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Criar a ficha' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Abrir a ficha existente' })).toBeTruthy())
  })

  it('sem conta que publique, explica e não cria', async () => {
    search.value = { produto: 'p-1' }
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account({ canPublish: false })]))
    await render(() => <ListingDraftNewPage />)
    expect(screen.getByText('Nenhuma conta conectada publica anúncio pelo sistema ainda.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Criar a ficha' })).toBeNull()
  })
})

describe('cadastro do produto (CA 15)', () => {
  it('"Publicar este produto" só com conta que publica; o "Copiar o código" continua', async () => {
    vi.mocked(api.useGetProductChannelLinks).mockReturnValue(query({ linkedListings: 0 }))
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account()]))
    await render(() => <ProductChannelHint productId="p-1" code="P-001" />)
    expect(screen.getByRole('link', { name: 'Publicar este produto' })).toBeTruthy()
    expect(screen.getByRole('button', { name: /Copiar o código/ })).toBeTruthy()
  })

  it('sem conta que publique, só o "Copiar o código"', async () => {
    vi.mocked(api.useGetProductChannelLinks).mockReturnValue(query({ linkedListings: 0 }))
    vi.mocked(api.useListChannelAccounts).mockReturnValue(query([account({ canPublish: false })]))
    await render(() => <ProductChannelHint productId="p-1" code="P-001" />)
    expect(screen.queryByRole('link', { name: 'Publicar este produto' })).toBeNull()
    expect(screen.getByRole('button', { name: /Copiar o código/ })).toBeTruthy()
  })
})

describe('ficha reprovada ou com erro (M3)', () => {
  it('oferece Corrigir, Encerrar e Excluir; Corrigir manda a versão lida', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft({ status: 'Rejected', statusLabel: 'Reprovado pelo canal', editable: false, canDelete: true, issues: [], version: 7 })))
    vi.mocked(api.reopenChannelListingDraft).mockResolvedValue(draft() as never)
    await render(() => <ListingDraftPage />)
    expect(screen.getByRole('button', { name: 'Encerrar' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Excluir ficha' })).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Corrigir' }))
    await waitFor(() => expect(api.reopenChannelListingDraft).toHaveBeenCalledWith('acc-1', 'd-1', { version: 7 }))
  })
})
