import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ChannelAccountSummary, DraftPictureDto, DraftVariationDto, ListingDraftVariationsDto, ListingPublishPreviewDto, ListingDraftDto, ListingDraftMediaDto, ListingDraftIssueDto, ListingDraftSpecsDto, SpecFieldDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { DraftsView } from './DraftsView'
import {
  descriptionCounter, DRAFT_DICAS, draftStripe, feeLabel, publishPollDelay, twoFactorNeed, EMPTY_DRAFTS_TITLE, issuesBySection, issuesLabel, issueTarget, MEDIA_EMPTY_TITLE, pictureChipTone, pictureCounter, picturesInOrder, readConflict,
  requiredLabel, specOriginTone, togglePicture, commonPrice, draftSections, keepPrice, variationChipTone, VARIATIONS_EMPTY_TITLE,
} from './drafts'
import { DraftMediaSection } from './ListingDraftMedia'
import { DraftPublishSection } from './ListingDraftPublish'
import { ListingDraftNewPage } from './ListingDraftNewPage'
import { ListingDraftPage } from './ListingDraftPage'
import { DraftVariationsSection } from './ListingDraftVariations'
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
  useGetChannelListingDraftSpecs: vi.fn(),
  useListChannelCategories: vi.fn(),
  useSearchChannelCategories: vi.fn(),
  setChannelListingDraftCategory: vi.fn(),
  saveChannelListingDraftAttributes: vi.fn(),
  checkChannelListingDraft: vi.fn(),
  useGetChannelListingDraftMedia: vi.fn(),
  saveChannelListingDraftPictures: vi.fn(),
  saveChannelListingDraftDescription: vi.fn(),
  resendChannelListingDraftDescription: vi.fn(),
  retryChannelListingDraftPictures: vi.fn(),
  useGetChannelListingDraftPreview: vi.fn(),
  refreshChannelListingDraftPreview: vi.fn(),
  publishChannelListingDraft: vi.fn(),
  retryChannelListingDraft: vi.fn(),
  copyChannelListingDraft: vi.fn(),
  useGetChannelListingDraftVariations: vi.fn(),
  selectChannelListingDraftVariations: vi.fn(),
  linkChannelListingDraftVariations: vi.fn(),
  retryChannelListingDraftVariations: vi.fn(),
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

const field = (over: Partial<SpecFieldDto> = {}): SpecFieldDto => ({
  id: 'BRAND', name: 'Marca', type: 'List', required: true, locked: false, units: [], maxLength: null, values: [{ id: 'b-1', name: 'Ferrax' }, { id: 'b-2', name: 'Bosch' }],
  valueId: 'b-1', value: null, unit: null, origin: 'Product', originLabel: 'Do produto', problem: null, fromProduct: true, ...over,
})
const specs = (over: Partial<ListingDraftSpecsDto> = {}): ListingDraftSpecsDto => ({
  draftId: 'd-1', version: 1, editable: true, usesCategories: true, channelName: 'Canal Teste', category: null, suggestions: [], suggestionsPending: false, fields: [],
  requiredCount: 0, requiredFilled: 0, listingTypes: null, listingTypesPending: false, listingType: null, conditions: [], condition: 'New', warrantyMonths: 12,
  manufacturingDays: 5, manufacturingDaysMax: null, refurbishedMinWarrantyDays: null, warnings: [], checkedAt: null, checkPending: false, canCheckWithChannel: false,
  issues: [], catalogOnlyUrl: null, nextStep: 'Escolher a categoria', suggestionsEmpty: false, ...over,
})
const preview = (over: Partial<ListingPublishPreviewDto> = {}): ListingPublishPreviewDto => ({
  draftId: 'd-1', accountId: 'acc-1', version: 3, status: 'Ready', statusLabel: 'Pronta para publicar', waitingAccount: false, channelName: 'Canal Teste',
  previewVersion: 'pv-1', canPublish: true, canRetry: false, canCopy: false, twoFactorRequired: false, blockers: [], warnings: [], title: 'Mesa de jantar',
  channelAssignsTitle: false, categoryName: 'Casa > Mesas', listingType: 'gold', listingTypeName: 'Clássico', pictureCount: 2, price: 150, minimum: 100, quantity: 10,
  available: 10, canSeeCost: true, unitCost: 40, taxPercent: 7, taxState: 'Estimated', feesState: 'Estimated',
  options: [{ listingType: 'gold', name: 'Clássico', current: true, fee: 18, feeState: 'Estimated', tax: 10.5, leftover: 81.5, leftoverPercent: 54.33 }],
  refreshNeeded: false, publishNote: null, moderationReason: null, moderationRemedy: null, moderationSection: null, listingUrl: null, matches: [], nextSteps: ['Publicar'],
  ...over,
})

const chosen = { id: 'C1', name: 'Furadeiras', path: 'Casa > Ferramentas > Furadeiras', state: 'Active', stateLabel: 'Ativa', catalogOnly: false, loaded: true, updatedAt: '2026-12-13T12:00:00Z' }

beforeEach(() => {
  vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs()))
  vi.mocked(api.useListChannelCategories).mockReturnValue(query({ nodes: [], loading: false }))
  vi.mocked(api.useSearchChannelCategories).mockReturnValue(query({ nodes: [], loading: false }))
  vi.mocked(api.useGetChannelListingDraftMedia).mockReturnValue(query(media()))
  vi.mocked(api.useGetChannelListingDraftPreview).mockReturnValue(query(preview()))
  vi.mocked(api.refreshChannelListingDraftPreview).mockResolvedValue(undefined as never)
})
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

describe('Categoria e ficha técnica (MKT-06b)', () => {
  it('regras de tela: contador e cor da origem', () => {
    expect(requiredLabel(12, 14)).toBe('12 de 14 obrigatórios')
    expect(requiredLabel(0, 1)).toBe('0 de 1 obrigatório')
    expect(specOriginTone('Product')).toBe('ok')
    expect(specOriginTone('Remembered')).toBe('info')
    expect(specOriginTone('Typed')).toBe('neutral')
    expect(issueTarget(issue({ action: 'choose_category', field: 'category' }), 'p', 'a')).toEqual({ kind: 'field', field: 'category' })
  })

  it('sem categoria: as sugestões e o vazio que convida a escolher', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs({
      suggestions: [{ source: 'channel', label: 'Sugerida pelo Canal Teste', id: 'C1', name: 'Furadeiras', path: 'Casa > Ferramentas > Furadeiras', choosable: true }],
    })))
    vi.mocked(api.setChannelListingDraftCategory).mockResolvedValue(specs() as never)
    await render(() => <ListingDraftPage />)
    expect(screen.getByText('Escolha a categoria para ver a ficha técnica.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))
    await waitFor(() => expect(api.setChannelListingDraftCategory).toHaveBeenCalledWith('acc-1', 'd-1', { categoryId: 'C1', version: 1, confirmDrop: false }))
    expect(screen.queryByText('Nenhuma sugestão: escolha na árvore.')).toBeNull()
  })

  it('o canal não sugeriu nada: convida a escolher na árvore', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs({ suggestionsEmpty: true })))
    await render(() => <ListingDraftPage />)
    expect(screen.getByText('Nenhuma sugestão: escolha na árvore.')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Procurar na árvore' })).toBeTruthy()
  })

  it('trocar a categoria que apaga valores pede confirmação e repete com confirmDrop', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs({
      category: chosen, suggestions: [{ source: 'memory', label: 'Usada da última vez', id: 'C2', name: 'Lixadeiras', path: null, choosable: true }],
    })))
    vi.mocked(api.setChannelListingDraftCategory)
      .mockRejectedValueOnce(new ApiError(409, { code: 'category_drops_values', detail: 'Trocar a categoria apaga os valores que não existem na nova. Trocar?' }))
      .mockResolvedValueOnce(specs() as never)
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    await render(() => <ListingDraftPage />)
    fireEvent.click(screen.getByRole('button', { name: 'Escolher' }))
    await waitFor(() => expect(api.setChannelListingDraftCategory).toHaveBeenCalledTimes(2))
    expect(confirm).toHaveBeenCalledWith('Trocar a categoria apaga os valores que não existem na nova. Trocar?')
    expect(vi.mocked(api.setChannelListingDraftCategory).mock.calls[1][2]).toMatchObject({ categoryId: 'C2', confirmDrop: true })
    confirm.mockRestore()
  })

  it('ficha técnica: contador, origem, obrigatório, travado e salvar só o que mudou', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs({
      category: chosen, requiredCount: 2, requiredFilled: 1,
      fields: [field(), field({ id: 'INF', name: 'Inferido', type: 'Text', locked: true, values: [], valueId: null, origin: null, originLabel: null }),
        field({ id: 'COLOR', name: 'Cor', required: false, values: [{ id: 'red', name: 'Vermelho' }], valueId: null, origin: null, originLabel: null, fromProduct: false })],
    })))
    vi.mocked(api.saveChannelListingDraftAttributes).mockResolvedValue(specs() as never)
    const { container } = await render(() => <ListingDraftPage />)
    expect(container.textContent).toContain('1 de 2 obrigatórios')
    expect(container.textContent).toContain('Do produto')
    expect(container.textContent).toContain('Obrigatório para o canal')
    expect(container.textContent).toContain('Preenchido pelo canal.')
    fireEvent.change(screen.getByLabelText('Cor'), { target: { value: 'red' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar ficha técnica' }))
    await waitFor(() => expect(api.saveChannelListingDraftAttributes).toHaveBeenCalled())
    expect(vi.mocked(api.saveChannelListingDraftAttributes).mock.calls[0][2]).toEqual({
      values: [{ attributeId: 'COLOR', valueId: 'red', value: null, unit: null, clear: false }], version: 1,
    })
  })

  it('tipos da conta no formulário, aviso do canal e "Conferir com o canal"', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(specs({
      category: chosen, listingTypes: [{ id: 'gold', name: 'Ouro', note: 'Mais exposição' }], canCheckWithChannel: true,
      warnings: [{ attributeId: null, message: 'Fotos com fundo branco vendem mais' }],
    })))
    vi.mocked(api.checkChannelListingDraft).mockResolvedValue(specs() as never)
    const { container } = await render(() => <ListingDraftPage />)
    expect(screen.getByRole('option', { name: 'Ouro — Mais exposição' })).toBeTruthy()
    expect(screen.queryByRole('option', { name: 'Premium' })).toBeNull()
    expect(container.textContent).toContain('Fotos com fundo branco vendem mais')
    fireEvent.click(screen.getByRole('button', { name: 'Conferir com o canal' }))
    await waitFor(() => expect(api.checkChannelListingDraft).toHaveBeenCalledWith('acc-1', 'd-1', { version: 1 }))
  })

  it('com erro do canal: diz que a ficha continua salva e oferece tentar de novo', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useGetChannelListingDraft).mockReturnValue(query(draft()))
    vi.mocked(api.useGetChannelListingDraftSpecs).mockReturnValue(query(undefined, { isError: true }))
    const { container } = await render(() => <ListingDraftPage />)
    expect(container.textContent).toContain('O canal não respondeu. A ficha continua salva; tente de novo em alguns minutos.')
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

const picture = (over: Partial<DraftPictureDto> = {}): DraftPictureDto => ({
  attachmentId: 'a-1', galleryPosition: 0, selected: true, position: 0, principal: true, width: 800, height: 800, problem: null, chip: 'sent', chipLabel: 'Enviada',
  channelReason: null, ...over,
})
function media(over: Partial<ListingDraftMediaDto> = {}): ListingDraftMediaDto {
  return {
    draftId: 'd-1', productId: 'p-1', version: 1, editable: true, usesPictures: true, minPictures: 1, maxPictures: 10, minSidePx: 500, selectedCount: 1, galleryChanged: false,
    pictures: [picture()],
    description: { text: 'Mesa de madeira.', own: false, productText: 'Mesa de madeira.', max: 5000, length: 16, required: true, sentAt: null, error: null, canResend: false },
    warnings: [], issues: [], nextStep: 'Ver a prévia', ...over,
  }
}

describe('fotos e descrição da ficha (MKT-06c)', () => {
  it('conta, ordena e escolhe as fotos sem perder a ordem das outras', () => {
    expect(pictureCounter(5, 10)).toBe('5 de 10')
    expect(descriptionCounter(16, 5000)).toContain('16')
    expect(togglePicture(['a', 'b'], 'c')).toEqual(['a', 'b', 'c'])
    expect(togglePicture(['a', 'b', 'c'], 'b')).toEqual(['a', 'c'])
    const all = [picture({ attachmentId: 'x', selected: false }), picture({ attachmentId: 'y' }), picture({ attachmentId: 'z' })]
    expect(picturesInOrder(all, ['z', 'y']).map((p) => p.attachmentId)).toEqual(['z', 'y', 'x'])
    expect(pictureChipTone('rejected')).toBe('crit')
    expect(pictureChipTone('small')).toBe('warn')
    expect(pictureChipTone('sent')).toBe('ok')
  })

  it('mostra a principal, o motivo da recusa, o aviso da galeria e a descrição própria', async () => {
    vi.mocked(api.useGetChannelListingDraftMedia).mockReturnValue(query(media({
      galleryChanged: true,
      pictures: [picture(), picture({ attachmentId: 'a-2', position: 1, principal: false, chip: 'rejected', chipLabel: 'Recusada pelo canal', channelReason: "marca d'água" })],
      description: { text: 'Texto meu.', own: true, productText: 'Mesa.', max: 60, length: 10, required: true, sentAt: null, error: 'texto inválido', canResend: true },
      warnings: [{ field: 'description', code: 'phone', message: 'A descrição tem um telefone.' }],
    })))
    await render(() => <DraftMediaSection accountId="acc-1" draftId="d-1" productId="p-1" editable />, ['view', 'edit', 'publish'])
    expect(screen.getByText('2 de 10')).toBeTruthy()
    expect(screen.getByText('Principal')).toBeTruthy()
    expect(screen.getByText("Recusada pelo canal: marca d'água")).toBeTruthy()
    expect(screen.getByText('A galeria do produto mudou: confira as fotos.')).toBeTruthy()
    expect(screen.getByText('Própria deste anúncio')).toBeTruthy()
    expect(screen.getByText('A descrição tem um telefone.')).toBeTruthy()
    expect(screen.getByText('Descrição não enviada: texto inválido')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Reenviar descrição' })).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: 'Tornar principal' }))
    vi.mocked(api.saveChannelListingDraftPictures).mockResolvedValue(media())
    fireEvent.click(screen.getByRole('button', { name: 'Salvar fotos' }))
    await waitFor(() => expect(api.saveChannelListingDraftPictures).toHaveBeenCalledWith('acc-1', 'd-1', { attachmentIds: ['a-2', 'a-1'], version: 1 }))
  })

  it('sem fotos no produto leva à galeria; erro e reenvio sem permissão', async () => {
    vi.mocked(api.useGetChannelListingDraftMedia).mockReturnValue(query(media({ pictures: [], selectedCount: 0 })))
    const view = await render(() => <DraftMediaSection accountId="acc-1" draftId="d-1" productId="p-1" editable />)
    expect(screen.getByText(MEDIA_EMPTY_TITLE)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Abrir as fotos do produto' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Reenviar descrição' })).toBeNull()
    view.unmount()

    vi.mocked(api.useGetChannelListingDraftMedia).mockReturnValue(query(undefined, { isError: true }))
    await render(() => <DraftMediaSection accountId="acc-1" draftId="d-1" productId="p-1" editable />)
    expect(screen.getByText('Não foi possível carregar as fotos e a descrição')).toBeTruthy()
  })
})

describe('publicar e acompanhar (MKT-06d)', () => {
  it('regras: faixa lateral, tarifa e o 403 de 2FA', () => {
    expect(draftStripe('Rejected')).toContain('border-l-crit')
    expect(draftStripe('Checking')).toContain('border-l-warn')
    expect(draftStripe('Ready')).toBe('')
    expect(feeLabel(null, 'NotInformed')).toBe('Tarifa: o canal não informa antes da venda')
    expect(twoFactorNeed(new ApiError(403, { code: 'two_factor_required', enrolled: false }))).toBe('enroll')
    expect(twoFactorNeed(new ApiError(403, { code: 'two_factor_invalid' }))).toBe('invalid')
    // B6: a conferência da prévia espera mais a cada rodada e para depois de uns 30 minutos.
    expect([publishPollDelay(0), publishPollDelay(20), publishPollDelay(60), publishPollDelay(80)]).toEqual([5_000, 15_000, 60_000, false])
    expect(twoFactorNeed(new ApiError(403, { code: 'forbidden' }))).toBeNull()
  })

  it('mostra quanto sobra e publica com a prévia vista', async () => {
    vi.mocked(api.publishChannelListingDraft).mockResolvedValue(preview({ status: 'Publishing' }) as never)
    await render(() => <DraftPublishSection accountId="acc-1" draftId="d-1" title="Mesa" />, ['view', 'edit', 'publish'])
    expect(screen.getByText(/Tarifa estimada: R\$\s18,00/)).toBeTruthy()
    expect(screen.getByText(/Sobra:/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Publicar no Canal Teste' }))
    await waitFor(() => expect(api.publishChannelListingDraft).toHaveBeenCalledWith('acc-1', 'd-1', { version: 3, previewVersion: 'pv-1', code: null }))
  })

  it('sem custo e sem publicar: não mostra o botão nem o quanto sobra', async () => {
    vi.mocked(api.useGetChannelListingDraftPreview).mockReturnValue(query(preview({ canSeeCost: false })))
    await render(() => <DraftPublishSection accountId="acc-1" draftId="d-1" title="Mesa" />)
    expect(screen.getByText('Sem acesso ao custo')).toBeTruthy()
    expect(screen.queryByRole('button', { name: /Publicar no/ })).toBeNull()
  })

  it('reprovado pelo canal mostra o motivo e como corrigir; dobro mostra os anúncios', async () => {
    vi.mocked(api.useGetChannelListingDraftPreview).mockReturnValue(query(preview({
      status: 'Rejected', statusLabel: 'Reprovado pelo canal', canPublish: false, previewVersion: null, moderationReason: 'Foto com marca', moderationRemedy: 'Troque a foto',
      matches: [{ externalId: 'X1', url: 'https://canal.example/X1' }],
    })))
    await render(() => <DraftPublishSection accountId="acc-1" draftId="d-1" title="Mesa" />, ['view', 'edit', 'publish'])
    expect(screen.getByText('Foto com marca')).toBeTruthy()
    expect(screen.getByText('Troque a foto')).toBeTruthy()
    expect(screen.getByText('Pode haver anúncio em dobro: confira no canal.')).toBeTruthy()
  })

  it('carregando e erro', async () => {
    vi.mocked(api.useGetChannelListingDraftPreview).mockReturnValue(query(undefined, { isError: true }))
    await render(() => <DraftPublishSection accountId="acc-1" draftId="d-1" title="Mesa" />)
    expect(screen.getByText('Não foi possível montar a prévia.')).toBeTruthy()
  })
})

describe('variações da ficha (MKT-06e)', () => {
  const variation = (over: Partial<DraftVariationDto> = {}): DraftVariationDto => ({
    productId: 'v-1', code: 'CAM-AZ', label: 'Azul', active: true, selected: true, price: 89.9, minimum: 50, publishedStock: 5, pictures: 2, status: 'Selected',
    statusLabel: 'A publicar', reason: null, note: null, suggestion: null, suggestionAction: null,
    values: [{ name: 'Cor', value: 'Azul', attributeId: 'COLOR', valueId: '52049', channelValue: 'Azul', problem: null }], ...over,
  })
  const section = (over: Partial<ListingDraftVariationsDto> = {}): ListingDraftVariationsDto => ({
    draftId: 'd-1', version: 3, editable: true, shape: 'InListing', samePriceRequired: true, maxVariations: 100, checkLinks: true,
    channelAttributes: [{ id: 'COLOR', name: 'Cor' }],
    attributes: [{ name: 'Cor', attributeId: 'COLOR', attributeName: 'Cor', acceptsText: false, values: [{ id: '52049', name: 'Azul' }, { id: '52055', name: 'Preto' }] }],
    variations: [variation(), variation({ productId: 'v-2', code: 'CAM-GR', label: 'Grafite', price: 99.9,
      values: [{ name: 'Cor', value: 'Grafite', attributeId: 'COLOR', valueId: null, channelValue: null, problem: '"Grafite" não está na lista de "Cor" do canal: escolha um valor.' }] }),
    variation({ productId: 'v-3', code: 'CAM-VD', label: 'Verde', selected: false, publishedStock: 0, statusLabel: 'Fora do anúncio', status: 'NotSelected', reason: 'Sem estoque para publicar.' })],
    progress: null, nextStep: 'Escolher as variações', ...over,
  })

  it('regras: seção só com grade, ação leva às variações, preço mais comum e chips', () => {
    expect(draftSections(false).map((s) => s.key)).not.toContain('variations')
    expect(draftSections(true).map((s) => s.key)).toContain('variations')
    expect(issueTarget(issue({ action: 'keep_price', field: 'variations' }), 'p-1', 'acc-1')).toEqual({ kind: 'field', field: 'variations' })
    expect(commonPrice([99.9, 89.9, 89.9])).toBe(89.9)
    expect(commonPrice([99.9, 89.9])).toBe(89.9)
    expect(keepPrice([{ productId: 'a', selected: true, price: 89.9 }, { productId: 'b', selected: true, price: 99.9 }], 89.9)).toEqual(['a'])
    expect(variationChipTone('Published')).toBe('ok')
    expect(variationChipTone('Failed')).toBe('crit')
  })

  it('mostra a tabela e o cartão, o motivo, o valor sem par e publica só as do mesmo preço', async () => {
    vi.mocked(api.useGetChannelListingDraftVariations).mockReturnValue(query(section()))
    vi.mocked(api.selectChannelListingDraftVariations).mockResolvedValue(section())
    vi.mocked(api.linkChannelListingDraftVariations).mockResolvedValue(section())
    await render(() => <DraftVariationsSection accountId="acc-1" draftId="d-1" productId="p-1" editable />)
    expect(screen.getAllByText('Sem estoque para publicar.').length).toBe(2)
    expect(screen.getAllByText('"Grafite" não está na lista de "Cor" do canal: escolha um valor.').length).toBe(2)
    expect(screen.getByText('Mesmo preço para todas')).toBeTruthy()

    fireEvent.change(screen.getAllByLabelText('Valor do canal para Grafite')[0], { target: { value: '52055' } })
    await waitFor(() => expect(api.linkChannelListingDraftVariations).toHaveBeenCalledWith('acc-1', 'd-1',
      { attributes: [], values: [{ name: 'Cor', value: 'Grafite', valueId: '52055', text: null }], version: 3 }))

    fireEvent.click(screen.getByRole('button', { name: /^Publicar só as de R\$\s89,90$/ }))
    await waitFor(() => expect(api.selectChannelListingDraftVariations).toHaveBeenCalledWith('acc-1', 'd-1', { productIds: ['v-1'], version: 3 }))
  })

  it('família publicada em parte oferece tentar só as que faltam; vazio e erro', async () => {
    vi.mocked(api.useGetChannelListingDraftVariations).mockReturnValue(query(section({
      editable: false, shape: 'ListingPerVariation', samePriceRequired: false, progress: '1 de 2 publicadas', nextStep: 'Ver as variações no canal',
      variations: [variation({ status: 'Published', statusLabel: 'Publicada' }), variation({ productId: 'v-2', label: 'Preto', status: 'Failed', statusLabel: 'Não publicada', note: 'Recusada pelo canal: foto' })],
    })))
    vi.mocked(api.retryChannelListingDraftVariations).mockResolvedValue({} as never)
    const view = await render(() => <DraftVariationsSection accountId="acc-1" draftId="d-1" productId="p-1" editable />, ['view', 'edit', 'publish'])
    expect(screen.getByText('1 de 2 publicadas')).toBeTruthy()
    expect(screen.getByText('Próximo passo: Ver as variações no canal')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Tentar de novo só as que faltam' }))
    await waitFor(() => expect(api.retryChannelListingDraftVariations).toHaveBeenCalledWith('acc-1', 'd-1', { version: 3 }))
    view.unmount()

    vi.mocked(api.useGetChannelListingDraftVariations).mockReturnValue(query(section({ variations: [variation({ active: false })] })))
    const empty = await render(() => <DraftVariationsSection accountId="acc-1" draftId="d-1" productId="p-1" editable />)
    expect(screen.getByText(VARIATIONS_EMPTY_TITLE)).toBeTruthy()
    empty.unmount()

    vi.mocked(api.useGetChannelListingDraftVariations).mockReturnValue(query(undefined, { isError: true }))
    await render(() => <DraftVariationsSection accountId="acc-1" draftId="d-1" productId="p-1" editable />)
    expect(screen.getByText('Não foi possível carregar as variações')).toBeTruthy()
  })
})
