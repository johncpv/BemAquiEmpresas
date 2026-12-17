import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ListingBatchDto, ListingBatchHeldDto, ListingBatchRowDto, ListingBatchSelectionDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { createLabel, EMPTY_SELECTION_TITLE, progressLabel, rowsOfTab, selectAll, stepOf, toggle } from './batch'
import { HeldBatchSends } from './HeldBatchSends'
import { ListingBatchPage } from './ListingBatchPage'

const search = vi.hoisted(() => ({ value: {} as Record<string, string> }))

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListChannelListingBatchCandidates: vi.fn(),
  useGetChannelListingBatch: vi.fn(),
  useListHeldChannelListingBatchSends: vi.fn(),
  useGetChannelListingDraftSpecs: vi.fn(() => ({ data: undefined })),
  createChannelListingBatch: vi.fn(),
  previewChannelListingBatch: vi.fn(),
  publishChannelListingBatch: vi.fn(),
  approveChannelListingBatchSend: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useSearch: () => search.value,
  useNavigate: () => vi.fn(),
}))

const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation([{ code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' }] as PermissionModule[], true),
  tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})
const query = (data: unknown, over: Record<string, unknown> = {}) => ({ isPending: false, isError: false, data, refetch: vi.fn(), ...over }) as never

async function render(ui: () => ReactNode, actions = ['view', 'edit', 'publish']) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const rendered = renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <ThemeProvider><NavigationContext.Provider value={navigationOf(actions)}>{ui()}</NavigationContext.Provider></ThemeProvider>
    </QueryClientProvider>
  ))
  await waitFor(() => expect(rendered.container.firstElementChild).not.toBeNull())
  return rendered
}

const selection = (over: Partial<ListingBatchSelectionDto> = {}): ListingBatchSelectionDto => ({
  items: [
    { productId: 'p-1', code: 'P-001', name: 'Mesa', categoryName: 'Móveis', brandName: null, hasPhotos: true, isGrade: false, publishedStock: 4, reason: null },
    { productId: 'p-2', code: 'P-002', name: 'Cadeira', categoryName: 'Móveis', brandName: null, hasPhotos: true, isGrade: false, publishedStock: 2, reason: 'Já tem ficha aberta nesta conta.' },
  ],
  total: 2, maxProducts: 200, categories: [{ id: 'c-1', name: 'Móveis' }], brands: [], ...over,
})
const row = (over: Partial<ListingBatchRowDto> = {}): ListingBatchRowDto => ({
  draftId: 'd-1', productId: 'p-1', code: 'P-001', name: 'Mesa', title: 'Mesa de jantar', categoryId: 'MLB1', categoryName: 'Mesas', categoryChip: 'Sugerida: confira', issues: 1,
  price: 150, leftoverPercent: 22.5, listingType: 'classic', condition: 'New', status: 'Draft', statusLabel: 'Rascunho', tab: 'CategoryCheck', reason: null, listingId: null, version: 1, ...over,
})
const batch = (over: Partial<ListingBatchDto> = {}): ListingBatchDto => ({
  id: 'b-1', accountId: 'acc-1', state: 'Open', total: 2, processed: 2, created: 2, listingType: null, createdBy: 'Ana', createdAt: '2026-12-16T12:00:00Z', stalled: false,
  skipped: [], rows: [row(), row({ draftId: 'd-2', name: 'Banco', title: null, categoryChip: 'Lembrada', issues: 0, status: 'Ready', statusLabel: 'Pronta', tab: 'Ready' })],
  tabs: [{ tab: 'Ready', label: 'Prontas', count: 1 }, { tab: 'CategoryCheck', label: 'Categoria a conferir', count: 1 }], sends: [],
  result: { published: 0, underReview: 0, rejected: 0, failed: 0, sending: 0, text: 'Nada publicado ainda', nextSteps: [] },
  caps: { perSendMax: 50, perDayMax: 200, sentInWindow: 12, batchLimit: 20, perSendCeiling: 200, perDayCeiling: 1000, version: 1 },
  canSeeCost: true, canPublish: true, canApprove: false, canEdit: true, version: 1, ...over,
})

afterEach(() => { vi.clearAllMocks(); search.value = {} })

describe('regras de tela de Publicar vários (MKT-06g)', () => {
  it('textos do botão e do andamento', () => {
    expect(createLabel(0)).toBe('Marque os produtos')
    expect(createLabel(1)).toBe('Criar fichas de 1 produto')
    expect(createLabel(120)).toBe('Criar fichas de 120 produtos')
    expect(progressLabel(80, 120)).toBe('Criando fichas: 80 de 120')
    expect(progressLabel(130, 120)).toBe('Criando fichas: 120 de 120')
  })

  it('passo pelo lote, seleção e abas', () => {
    expect(stepOf(undefined)).toBe(0)
    expect(stepOf({ state: 'Creating', rows: [] })).toBe(1)
    expect(stepOf({ state: 'Open', rows: [{ tab: 'Ready' }] })).toBe(1)
    expect(stepOf({ state: 'Open', rows: [{ tab: 'Ready' }, { tab: 'Sending' }] })).toBe(2)
    expect(stepOf({ state: 'Open', rows: [{ tab: 'Published' }, { tab: 'Failed' }] })).toBe(3)
    expect(toggle(['a'], 'a')).toEqual([])
    expect(toggle(['a'], 'b')).toEqual(['a', 'b'])
    expect(selectAll([{ productId: 'a' }, { productId: 'b', reason: 'x' }, { productId: 'c' }], 1)).toEqual(['a'])
    expect(rowsOfTab([{ tab: 'Ready' }, { tab: 'Failed' }], 'Failed')).toHaveLength(1)
  })
})

describe('tela Publicar vários (MKT-06g CA 12)', () => {
  it('escolher: contagem, quem não entra com o motivo e "Criar fichas de N produtos"', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useListChannelListingBatchCandidates).mockReturnValue(query(selection()))
    vi.mocked(api.createChannelListingBatch).mockResolvedValue(batch())
    await render(() => <ListingBatchPage />)
    expect(screen.getByText('Escolher produtos').closest('li')?.getAttribute('aria-current')).toBe('step')
    expect(screen.getByText('Já tem ficha aberta nesta conta.')).not.toBeNull()
    expect((screen.getByLabelText('Marcar Cadeira') as HTMLInputElement).disabled).toBe(true)
    fireEvent.click(screen.getByText('Marcar os que podem entrar'))
    fireEvent.click(screen.getByText('Criar fichas de 1 produto'))
    await waitFor(() => expect(api.createChannelListingBatch).toHaveBeenCalledWith('acc-1', expect.objectContaining({ productIds: ['p-1'] })))
  })

  it('vazio com "Limpar filtros" e erro com "Tentar de novo"', async () => {
    search.value = { conta: 'acc-1' }
    vi.mocked(api.useListChannelListingBatchCandidates).mockReturnValue(query(selection({ items: [], total: 0 })))
    const { unmount } = await render(() => <ListingBatchPage />)
    expect(screen.getByText(EMPTY_SELECTION_TITLE)).not.toBeNull()
    expect(screen.getByText('Limpar filtros')).not.toBeNull()
    unmount()
    vi.mocked(api.useListChannelListingBatchCandidates).mockReturnValue(query(undefined, { isError: true }))
    await render(() => <ListingBatchPage />)
    expect(screen.getByText('Não foi possível carregar os produtos.')).not.toBeNull()
  })

  it('criando: andamento "Criando fichas: 80 de 120" em aria-live', async () => {
    search.value = { conta: 'acc-1', lote: 'b-1' }
    vi.mocked(api.useGetChannelListingBatch).mockReturnValue(query(batch({ state: 'Creating', total: 120, processed: 80, rows: [], tabs: [] })))
    await render(() => <ListingBatchPage />)
    expect(screen.getByText('Criando fichas: 80 de 120').getAttribute('aria-live')).toBe('polite')
  })

  it('revisar: chips de categoria, abas com contagem, quanto sobra e a prévia com o botão dos tetos', async () => {
    search.value = { conta: 'acc-1', lote: 'b-1' }
    vi.mocked(api.useGetChannelListingBatch).mockReturnValue(query(batch()))
    vi.mocked(api.previewChannelListingBatch).mockResolvedValue({
      text: '1 anúncio · preço médio R$ 150,00 · 3 unidades no canal', count: 1, averagePrice: 150, lowLeftover: 0, units: 3, buttonLabel: 'Publicar 1 pronto', now: 1, later: 0,
      dayCapReached: false, previewVersion: 'pv', notReady: [], twoFactorRequired: false, effect: 'Vai para o canal pela fila.',
    })
    await render(() => <ListingBatchPage />)
    expect(screen.getAllByText('Sugerida: confira').length).toBeGreaterThan(0)
    expect(screen.getByText('Lembrada')).not.toBeNull()
    expect(screen.getByRole('tab', { name: /Categoria a conferir/ }).textContent).toContain('1')
    expect(screen.getAllByText('22,5%')).toHaveLength(2)
    expect(screen.getAllByText(/Teto por dia/).length).toBeGreaterThan(0)
    fireEvent.click(screen.getByText(/Conferir antes de publicar/))
    await waitFor(() => expect(screen.getByText('Publicar 1 pronto')).not.toBeNull())
    expect(api.previewChannelListingBatch).toHaveBeenCalledWith('acc-1', 'b-1', { draftIds: ['d-2'] })
    expect(screen.getByText('1 anúncio · preço médio R$ 150,00 · 3 unidades no canal')).not.toBeNull()
  })

  it('sem custo, a coluna de quanto sobra some', async () => {
    search.value = { conta: 'acc-1', lote: 'b-1' }
    vi.mocked(api.useGetChannelListingBatch).mockReturnValue(query(batch({ canSeeCost: false })))
    await render(() => <ListingBatchPage />)
    expect(screen.queryByText('22,5%')).toBeNull()
    expect(screen.queryByText('Quanto sobra')).toBeNull()
  })

  it('resultado: a frase em aria-live e os próximos passos, com "Corrigir os reprovados" quando há reprovado', async () => {
    search.value = { conta: 'acc-1', lote: 'b-1' }
    vi.mocked(api.useGetChannelListingBatch).mockReturnValue(query(batch({
      rows: [row({ tab: 'Published', status: 'Published', statusLabel: 'Publicado', categoryChip: null }), row({ draftId: 'd-2', tab: 'Failed', status: 'Rejected', statusLabel: 'Reprovado pelo canal', categoryChip: null })],
      result: { published: 1, underReview: 0, rejected: 1, failed: 0, sending: 0, text: '1 publicado · 1 reprovado', nextSteps: ['Ver os anúncios publicados', 'Corrigir os reprovados'] },
    })))
    await render(() => <ListingBatchPage />)
    expect(screen.getByText('Resultado').closest('li')?.getAttribute('aria-current')).toBe('step')
    expect(screen.getByText('1 publicado · 1 reprovado').getAttribute('aria-live')).toBe('polite')
    expect(screen.getByText('Ver os anúncios publicados')).not.toBeNull()
    expect(screen.getByText('Corrigir os reprovados')).not.toBeNull()
    expect(screen.getByText('Pausar os publicados deste lote')).not.toBeNull()
    expect(screen.getByText('Corrigir')).not.toBeNull()
  })
})

describe('lotes retidos (MKT-06g CA 6)', () => {
  const held = (over: Partial<ListingBatchHeldDto> = {}): ListingBatchHeldDto => ({
    id: 's-1', batchId: 'b-1', state: 'Held', count: 30, requestedBy: 'Ana', requestedAt: '2026-12-16T12:00:00Z', seenPreview: '30 anúncios · preço médio R$ 80,00',
    currentPreview: '28 anúncios · preço médio R$ 81,00', currentReady: 28, currentPreviewVersion: 'cv', version: 3, ...over,
  })

  it('mostra a prévia vista e a de agora; quem aprova vê "Aprovar" e "Descartar"', async () => {
    vi.mocked(api.useListHeldChannelListingBatchSends).mockReturnValue(query([held()]))
    await render(() => <HeldBatchSends accountId="acc-1" />, ['view', 'approve'])
    expect(screen.getByText(/Quem pediu viu: 30 anúncios/)).not.toBeNull()
    expect(screen.getByText(/Agora: 28 anúncios/)).not.toBeNull()
    expect(screen.getByText('Aprovar')).not.toBeNull()
    expect(screen.getByText('Descartar')).not.toBeNull()
  })

  it('sem Aprovar, espera; expirado não aprova', async () => {
    vi.mocked(api.useListHeldChannelListingBatchSends).mockReturnValue(query([held(), held({ id: 's-2', state: 'Expired' })]))
    await render(() => <HeldBatchSends accountId="acc-1" />, ['view'])
    expect(screen.getByText('Aguardando quem tem Aprovar.')).not.toBeNull()
    expect(screen.getByText('Expirado')).not.toBeNull()
    expect(screen.queryByText('Aprovar')).toBeNull()
  })
})
