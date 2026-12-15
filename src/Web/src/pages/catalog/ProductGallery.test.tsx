import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { Outlet, RouterProvider, createMemoryHistory, createRootRoute, createRoute, createRouter } from '@tanstack/react-router'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ProductDetail, ProductGalleryView, ProductPhotoView } from '@/api/generated/model'
import { ProductGallery } from './ProductGallery'

const state = vi.hoisted(() => ({ query: {} as Record<string, unknown>, reorder: vi.fn(), refetch: vi.fn() }))

vi.mock('@/api/generated/bemaqui', () => ({
  useGetProductGallery: () => ({ refetch: state.refetch, ...state.query }),
  getGetProductGalleryQueryKey: (id: string) => ['gallery', id],
  getDownloadProductPhotoUrl: (id: string, a: string) => `/api/v1/catalog/products/${id}/photo/${a}`,
  reorderProductPhotos: (...args: unknown[]) => state.reorder(...args),
  uploadProductPhoto: vi.fn(), setProductPhotoVariant: vi.fn(), deleteProductPhoto: vi.fn(),
}))
vi.mock('@/api/http', async (original) => ({ ...(await original<typeof import('@/api/http')>()), apiBlobUrl: async () => 'blob:foto' }))
vi.mock('@/pages/use-can', () => ({ useCan: () => true }))

const photo = (id: string, position: number, over: Partial<ProductPhotoView> = {}): ProductPhotoView => ({
  id, attachmentId: `a-${id}`, position, isPrincipal: position === 0, fileName: `${id}.jpg`, contentType: 'image/jpeg', width: 1200, height: 1200, pending: false,
  tooSmallForChannels: false, formatNotAcceptedByChannels: false, variantAttribute: null, variantValue: null, variantValueMissing: false, ...over,
})
const gallery = (photos: ProductPhotoView[]): ProductGalleryView => ({
  productId: 'p', fromParent: false, version: 'v1', maxPhotos: 20, uploadsLeftThisHour: 30, photos, attributes: [],
})
const product = { id: 'p', saleName: 'Caneca' } as ProductDetail

function renderGallery() {
  const root = createRootRoute({ component: Outlet })
  const page = createRoute({ getParentRoute: () => root, path: '/', component: () => <ProductGallery product={product} canChannels={false} onChanged={() => undefined} /> })
  const router = createRouter({ routeTree: root.addChildren([page]), history: createMemoryHistory({ initialEntries: ['/'] }) })
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><RouterProvider router={router} /></QueryClientProvider>)
}

describe('bloco Fotos do produto (CAT-10b CA 3 e 14)', () => {
  beforeEach(() => { state.reorder.mockReset(); state.refetch.mockReset() })

  it('carregando mostra as miniaturas-esqueleto', async () => {
    state.query = { isPending: true, isError: false, data: undefined }
    renderGallery()
    expect(await screen.findByTestId('gallery-loading')).toBeTruthy()
  })

  it('erro diz o que houve e oferece tentar de novo', async () => {
    state.query = { isPending: false, isError: true, data: undefined }
    renderGallery()
    expect(await screen.findByText('Não foi possível carregar as fotos')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /Tentar de novo/ }))
    expect(state.refetch).toHaveBeenCalled()
  })

  it('vazio convida a enviar a primeira foto', async () => {
    state.query = { isPending: false, isError: false, data: gallery([]) }
    renderGallery()
    expect(await screen.findByText('Este produto ainda não tem fotos.')).toBeTruthy()
    expect(screen.getByText('Enviar fotos')).toBeTruthy()
    expect(screen.getByText('0 de 20')).toBeTruthy()
  })

  it('mostra a principal, os chips e grava a ordem inteira com a versão pelo teclado', async () => {
    state.query = { isPending: false, isError: false, data: gallery([photo('f1', 0), photo('f2', 1, { pending: true, variantAttribute: 'Cor', variantValue: 'Azul' })]) }
    state.reorder.mockResolvedValue(gallery([photo('f2', 0), photo('f1', 1)]))
    renderGallery()
    await screen.findByText('Cor: Azul')
    expect(screen.getAllByText('Principal').some((e) => e.hasAttribute('data-tone'))).toBe(true)
    expect(screen.getByText('Em verificação')).toBeTruthy()
    expect(screen.getByText('Cor: Azul')).toBeTruthy()
    expect(screen.getByText('2 de 20')).toBeTruthy()
    expect(await screen.findByAltText('Caneca, foto 1 de 2')).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Mover a foto 1 para a esquerda' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: 'Mover a foto 2 para a esquerda' }))
    await waitFor(() => expect(state.reorder).toHaveBeenCalledWith('p', { photoIds: ['f2', 'f1'], version: 'v1' }))
    fireEvent.click(screen.getByRole('button', { name: 'Tornar a foto 2 principal' }))
    await waitFor(() => expect(state.reorder).toHaveBeenCalledTimes(2))
  })
})
