import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ListingDto, ListingEditDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { ListingEditPanel } from './ListingEditPanel'
import { ListingSituationNotes, ListingStatusActions } from './ListingStatusActions'
import { batchPhrase, IMPORTED_EDIT, requestedLabel, statusActions } from './listingStatus'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  pauseChannelListing: vi.fn(),
  sendChannelListingChanges: vi.fn(),
  useGetChannelListingEdit: vi.fn(),
  useListHeldChannelListingRequests: () => ({ data: [] }),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))

const listing = (over: Partial<ListingDto> = {}): ListingDto => ({
  id: 'l-1', externalId: 'L1', title: 'Mesa de jantar', sellerSku: 'SKU-1', barcode: null, status: 'Active', fulfillment: 'Seller', isCatalog: false, hasVariations: false,
  channelPrice: 150, channelQuantity: 3, url: null, isNew: false, removed: false, removedAt: null, variations: [], link: null, soldUnits30d: null, soldAmount30d: null,
  stockByOrigin: false, origin: 'PublishedBySystem', draftId: 'd-1', statusLabel: 'Ativo', actions: ['Pause', 'Close'], requestedStatus: null, statusNote: null,
  changedInChannel: false, ...over,
})

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})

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

afterEach(() => vi.clearAllMocks())

describe('MKT-06f — situação do anúncio', () => {
  it('as ações seguem o servidor: nunca "Reativar" em encerrado', () => {
    expect(statusActions(['Close', 'Pause'])).toEqual(['Pause', 'Close'])
    expect(statusActions([])).toEqual([])
    expect(requestedLabel('Close')).toBe('Encerrando no canal…')
    expect(batchPhrase(2, 1)).toBe('2 anúncios no pedido · 1 ficou fora')
  })

  it('pausa com o resultado em aria-live e explica "Pausado por você"', async () => {
    vi.mocked(api.pauseChannelListing).mockResolvedValue({ requestId: 'r', state: 'Queued', message: 'Pedido enviado: anúncio pausado assim que o canal confirmar.', accepted: 1, skipped: [], warnings: [] })
    await render(() => <><ListingSituationNotes listing={listing({ statusLabel: 'Pausado por você', changedInChannel: true })} /><ListingStatusActions accountId="acc-1" listing={listing()} /></>)
    expect(screen.getByRole('button', { name: 'Dica: Pausado por você' })).toBeTruthy()
    expect(screen.getByText('Alterado no canal')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Reativar Mesa de jantar' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Pausar Mesa de jantar' }))
    await waitFor(() => expect(api.pauseChannelListing).toHaveBeenCalledWith('acc-1', 'l-1'))
    expect((await screen.findByText(/Pedido enviado: anúncio pausado/)).getAttribute('aria-live')).toBe('polite')
  })

  it('sem marketplaces.publish, nenhuma ação', async () => {
    await render(() => <div><ListingStatusActions accountId="acc-1" listing={listing()} /></div>, ['view'])
    expect(screen.queryByRole('button', { name: /Pausar/ })).toBeNull()
  })
})

describe('MKT-06f — o que muda no canal', () => {
  const edit = (over: Partial<ListingEditDto> = {}): ListingEditDto => ({
    listingId: 'l-1', draftId: 'd-1', version: 3, origin: 'PublishedBySystem', editable: true, notEditableReason: null, listingUrl: null,
    changes: [{ field: 'title', label: 'Título', changed: true, text: 'Título: alterado', lockedReason: null }, { field: 'description', label: 'Descrição', changed: false, text: 'Descrição: igual', lockedReason: null }],
    summary: 'Título: alterado', canSend: true, blocker: null, sending: false, waitingAccount: false, updateError: null, updatedAt: null, changedInChannel: false,
    channelChanges: [], channelSummary: null, productChanged: false, productSummary: null, listingTypes: [], rulesRead: false, canEdit: true, canPublish: true, ...over,
  })

  it('mostra o que muda e as escolhas de "Alterado no canal"', async () => {
    const blocker = 'O anúncio foi alterado no canal: escolha antes "Trazer para a ficha" ou "Reenviar a ficha".'
    vi.mocked(api.useGetChannelListingEdit).mockReturnValue({
      isPending: false, isError: false, data: edit({ changedInChannel: true, channelSummary: 'Título: alterado', canSend: false, blocker }),
    } as never)
    await render(() => <ListingEditPanel accountId="acc-1" listingId="l-1" />)
    expect(screen.getAllByText('Título: alterado').length).toBeGreaterThan(0)
    expect(screen.getByRole('button', { name: 'Trazer para a ficha' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Reenviar a ficha' })).toBeTruthy()
    // Revisão M1: com "Alterado no canal", enviar fica parado com o motivo à vista.
    const send = screen.getByRole('button', { name: 'Enviar alterações' }) as HTMLButtonElement
    expect(send.disabled).toBe(true)
    expect(document.getElementById(send.getAttribute('aria-describedby') ?? '')?.textContent).toBe(blocker)
  })

  it('"Enviar alterações" pede confirmação com o mesmo verbo (CA 2)', async () => {
    vi.mocked(api.sendChannelListingChanges).mockResolvedValue(edit({ sending: true, canSend: false }))
    vi.mocked(api.useGetChannelListingEdit).mockReturnValue({ isPending: false, isError: false, data: edit() } as never)
    await render(() => <ListingEditPanel accountId="acc-1" listingId="l-1" />)
    fireEvent.click(screen.getByRole('button', { name: 'Enviar alterações' }))
    expect(api.sendChannelListingChanges).not.toHaveBeenCalled()
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog.textContent).toContain('Título: alterado')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Enviar alterações' }))
    await waitFor(() => expect(api.sendChannelListingChanges).toHaveBeenCalledWith('acc-1', 'l-1', { version: 3 }))
  })

  it('o importado não edita: "Feito no canal"', async () => {
    vi.mocked(api.useGetChannelListingEdit).mockReturnValue({
      isPending: false, isError: false, data: edit({ origin: 'Imported', editable: false, notEditableReason: IMPORTED_EDIT, listingUrl: 'https://canal.example.com/L1', changes: [] }),
    } as never)
    await render(() => <ListingEditPanel accountId="acc-1" listingId="l-1" channelName="Canal Teste" />)
    expect(screen.getByText(IMPORTED_EDIT)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Ver no Canal Teste' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Enviar alterações' })).toBeNull()
  })
})
