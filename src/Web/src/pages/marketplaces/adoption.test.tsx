import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { ListingAdoptionDto } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { AdoptionBatchBar } from './AdoptionBatchActions'
import { adoptionStateLabel, channelPictureLabel, isReading, picturesPhrase, pricePhrase } from './adoption'
import { ListingAdoptionPanel } from './ListingAdoptionPanel'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useGetChannelListingAdoption: vi.fn(),
  readChannelListingForAdoption: vi.fn(),
  adoptChannelListing: vi.fn(),
  previewChannelListingAdoptionBatch: vi.fn(),
  adoptChannelListingBatch: vi.fn(),
  useGetTenantPublicContext: () => ({ data: { name: 'Empresa A' } }),
}))

const modules = (actions: string[]): PermissionModule[] => [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: true, enabled: true, actions, description: 'Canais de venda.' },
]
const navigationOf = (actions: string[]): NavigationValue => ({
  ...buildNavigation(modules(actions), true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {},
})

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

const adoption = (over: Partial<ListingAdoptionDto> = {}): ListingAdoptionDto => ({
  listingId: 'l-1', supported: true, eligible: true, refusal: null, needsLink: false, state: 'None', adoptionId: null, version: null, reason: null, preview: null,
  price: { channelPrice: 90, systemPrice: 150, minimum: 100, belowMinimum: null }, draftId: null, batchId: null, canEdit: true,
  confirm: 'O anúncio no canal não muda agora. Você passa a poder editá-lo pelo sistema.', ...over,
})

const mockAdoption = (data: ListingAdoptionDto) =>
  vi.mocked(api.useGetChannelListingAdoption).mockReturnValue({ data, isPending: false, isError: false, refetch: vi.fn() } as unknown as ReturnType<typeof api.useGetChannelListingAdoption>)

afterEach(() => vi.clearAllMocks())

describe('MKT-06i — adotar anúncio importado', () => {
  it('frases do preço, das fotos e da situação', () => {
    expect(pricePhrase(90, 150, (v) => `R$ ${v}`)).toBe('Preço no canal: R$ 90 · Pelo sistema: R$ 150')
    expect(pricePhrase(null, undefined, String)).toBeNull()
    expect(channelPictureLabel(0, 4)).toBe('Foto do canal 1 de 4')
    expect(picturesPhrase(0)).toBe('Sem fotos no canal')
    expect(adoptionStateLabel('Reading')).toBe('Lendo o anúncio no canal…')
    expect(isReading('Waiting')).toBe(true)
    expect(isReading('Ready')).toBe(false)
  })

  it('pede a leitura, mostra a prévia e confirma com o mesmo verbo', async () => {
    mockAdoption(adoption())
    vi.mocked(api.readChannelListingForAdoption).mockResolvedValue(adoption({ state: 'Reading' }))
    await render(() => <ListingAdoptionPanel accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText('Preço no canal: R$ 90,00 · Pelo sistema: R$ 150,00')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Adotar anúncio' }))
    await waitFor(() => expect(api.readChannelListingForAdoption).toHaveBeenCalledWith('acc-1', 'l-1'))
    expect((await screen.findByText(/Leitura do anúncio pedida/)).getAttribute('aria-live')).toBe('polite')
  })

  it('prévia pronta: atributos "Do canal", aviso da descrição e a confirmação', async () => {
    mockAdoption(adoption({
      state: 'Ready', adoptionId: 'a-1', version: 4,
      preview: {
        title: 'Dobradiça antiga', groupTitle: false, categoryId: 'CAT1', categoryName: 'Dobradiças', listingType: 'gold', condition: 'Novo', pictures: 4,
        attributes: [{ attributeId: 'BRAND', name: 'Marca', value: 'Marca Teste', origin: 'Do canal' }], description: null,
        notes: ['Não foi possível ler a descrição: complete na ficha.'],
      },
      price: { channelPrice: 90, systemPrice: 80, minimum: 100, belowMinimum: 'Abaixo do mínimo: corrija o preço.' },
    }))
    vi.mocked(api.adoptChannelListing).mockResolvedValue(adoption({ state: 'Adopted', draftId: 'd-1' }))
    await render(() => <ListingAdoptionPanel accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText('Marca: Marca Teste')).toBeTruthy()
    expect(screen.getByText('Do canal')).toBeTruthy()
    expect(screen.getByText('Abaixo do mínimo')).toBeTruthy()
    expect(screen.getByText(/4 fotos do canal/)).toBeTruthy()
    expect(screen.getByText('Não foi possível ler a descrição: complete na ficha.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Adotar anúncio' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog.textContent).toContain('O anúncio no canal não muda agora.')
    fireEvent.click(screen.getAllByRole('button', { name: 'Adotar anúncio' }).at(-1)!)
    await waitFor(() => expect(api.adoptChannelListing).toHaveBeenCalledWith('acc-1', 'l-1', { adoptionId: 'a-1', version: 4 }))
  })

  it('sem vínculo leva a "Vincular"; adotado oferece "Editar a ficha"; só ver não adota', async () => {
    mockAdoption(adoption({ eligible: false, needsLink: true, refusal: 'Vincule o anúncio a um produto para poder adotá-lo.' }))
    const { unmount } = await render(() => <ListingAdoptionPanel accountId="acc-1" listingId="l-1" />)
    expect(screen.getByRole('link', { name: 'Vincular' })).toBeTruthy()
    unmount()

    mockAdoption(adoption({ state: 'Adopted', draftId: 'd-1' }))
    const second = await render(() => <ListingAdoptionPanel accountId="acc-1" listingId="l-1" />)
    expect(screen.getByText('Adotado')).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Editar a ficha' })).toBeTruthy()
    second.unmount()

    mockAdoption(adoption({ canEdit: false }))
    await render(() => <ListingAdoptionPanel accountId="acc-1" listingId="l-1" />, ['view'])
    expect(screen.queryByRole('button', { name: 'Adotar anúncio' })).toBeNull()
  })

  it('lote: a prévia agrupada mostra os que ficam fora e o resumo antes de confirmar', async () => {
    vi.mocked(api.previewChannelListingAdoptionBatch).mockResolvedValue({
      selected: 3, eligible: 2, notEligible: [{ listingId: 'l-3', title: 'Dobradiça sem vínculo', reason: 'Vincule o anúncio a um produto para poder adotá-lo.' }],
      belowMinimum: 1, held: false, perBatchMax: 50, perDayMax: 200, usedToday: 0, summary: '2 elegíveis · 1 não elegível · 1 abaixo do mínimo', blocker: null,
    })
    await render(() => <AdoptionBatchBar accountId="acc-1" selected={['l-1', 'l-2', 'l-3']} onDone={() => undefined} />)
    fireEvent.click(screen.getByRole('button', { name: 'Adotar os selecionados' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog.textContent).toContain('2 elegíveis · 1 não elegível · 1 abaixo do mínimo')
    expect(dialog.textContent).toContain('Dobradiça sem vínculo')
    expect(api.adoptChannelListingBatch).not.toHaveBeenCalled()
  })
})
