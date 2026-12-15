import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { NoticeSourcePreview, NoticeSourceRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { PlatformNoticeSourcesPage } from './PlatformNoticeSourcesPage'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useListMarketplaceNoticeSources: vi.fn(),
  previewMarketplaceNoticeSources: vi.fn(),
  syncMarketplaceNoticeSources: vi.fn(),
  saveMarketplaceNoticeSources: vi.fn(),
}))
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => <a href={to} className={className}>{children}</a>,
}))
vi.mock('@/shell/PageHeading', () => ({ PageHeading: ({ title, actions }: { title: string; actions?: React.ReactNode }) => <header><h1>{title}</h1>{actions}</header> }))

const row = (over: Partial<NoticeSourceRow> = {}): NoticeSourceRow => ({
  channel: 'test', channelName: 'Canal Teste', entries: [], method: null, updatedAt: null, version: 0, reception: 'off_no_list', refusedToday: 0,
  lastRefusedAt: null, blockedToday: 3, canSync: true, officialUrl: 'https://canal.example/origens', ...over,
}) as NoticeSourceRow

const preview = (over: Partial<NoticeSourcePreview> = {}): NoticeSourcePreview => ({
  channel: 'test', method: 'pasted', entries: ['198.51.100.0/24', '203.0.113.7'], added: ['198.51.100.0/24', '203.0.113.7'], removed: [], kept: 0, problems: [],
  tooMany: false, maxEntries: 500, syncToken: null, ...over,
}) as NoticeSourcePreview

function renderPage(rows: NoticeSourceRow[]) {
  vi.mocked(api.useListMarketplaceNoticeSources).mockReturnValue({ isPending: false, isError: false, data: rows, refetch: vi.fn() } as never)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><PlatformNoticeSourcesPage /></QueryClientProvider>)
}

afterEach(() => vi.clearAllMocks())

describe('origens confiáveis por canal (MKT-00c3)', () => {
  it('mostra a recepção desligada por falta da lista e a saúde do dia', () => {
    renderPage([row()])
    expect(screen.getByText('Desligada: falta a lista')).not.toBeNull()
    expect(screen.getByText(/Recusados hoje com a recepção desligada/).textContent).toContain('3')
    expect(screen.getByText('Nenhum endereço cadastrado.')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Cadastrar lista' })).not.toBeNull()
  })

  it('salvar só depois da prévia e com o 2FA, mandando o texto, como chegou e a versão', async () => {
    vi.mocked(api.previewMarketplaceNoticeSources).mockResolvedValue(preview())
    vi.mocked(api.saveMarketplaceNoticeSources).mockResolvedValue(row({ reception: 'on' }) as never)
    renderPage([row()])
    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar lista' }))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).queryByRole('button', { name: 'Salvar lista' })).toBeNull()
    fireEvent.change(within(dialog).getByLabelText('Lista de endereços'), { target: { value: '203.0.113.7\n198.51.100.0/24' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Ver prévia' }))
    await within(dialog).findByLabelText('Prévia')
    expect(within(dialog).getAllByText(/Entram/)[0].textContent).toContain('Entram 2')
    const save = within(dialog).getByRole('button', { name: 'Salvar lista' }) as HTMLButtonElement
    expect(save.disabled).toBe(true)
    fireEvent.change(within(dialog).getByLabelText('Código do 2FA'), { target: { value: '123456' } })
    fireEvent.click(save)
    await waitFor(() => expect(api.saveMarketplaceNoticeSources).toHaveBeenCalledWith('test', { text: '203.0.113.7\n198.51.100.0/24', syncToken: null, totpCode: '123456', version: 0 }))
  })

  it('prévia com entrada recusada mostra o motivo e não deixa salvar', async () => {
    vi.mocked(api.previewMarketplaceNoticeSources).mockResolvedValue(preview({ problems: [{ value: '10.0.0.1', message: 'Endereço interno, local ou reservado.' }] }))
    renderPage([row()])
    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar lista' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Ver prévia' }))
    expect(await within(dialog).findByText(/Endereço interno/)).not.toBeNull()
    expect(within(dialog).queryByLabelText('Código do 2FA')).toBeNull()
  })

  it('"Sincronizar" recusado pelo canal mostra a mensagem e mantém o caminho de colar à mão', async () => {
    vi.mocked(api.syncMarketplaceNoticeSources).mockRejectedValue(new ApiError(503, {
      detail: 'A página oficial do canal recusou a leitura automática (HTTP 403). Abra a página, copie a lista de IPs e cole aqui.', code: 'notice_sources_sync_refused',
    }))
    renderPage([row()])
    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar lista' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Sincronizar' }))
    expect(await within(dialog).findByText(/recusou a leitura automática/)).not.toBeNull()
    expect(within(dialog).getByRole('link', { name: 'Abrir a página oficial' }).getAttribute('href')).toBe('https://canal.example/origens')
  })

  it('"Sincronizar" com a página lida preenche a lista e marca como sincronizada', async () => {
    vi.mocked(api.syncMarketplaceNoticeSources).mockResolvedValue(preview({ method: 'synced', syncToken: 'selo-1' }))
    vi.mocked(api.saveMarketplaceNoticeSources).mockResolvedValue(row() as never)
    renderPage([row()])
    fireEvent.click(screen.getByRole('button', { name: 'Cadastrar lista' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Sincronizar' }))
    await waitFor(() => expect((within(dialog).getByLabelText('Lista de endereços') as HTMLTextAreaElement).value).toBe('198.51.100.0/24\n203.0.113.7'))
    fireEvent.change(within(dialog).getByLabelText('Código do 2FA'), { target: { value: '654321' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Salvar lista' }))
    await waitFor(() => expect(api.saveMarketplaceNoticeSources).toHaveBeenCalledWith('test', expect.objectContaining({ syncToken: 'selo-1', totpCode: '654321' })))
  })

  it('lista ligada mostra os endereços e como chegaram', () => {
    renderPage([row({ reception: 'on', entries: ['203.0.113.7'], method: 'pasted', updatedAt: '2026-12-08T12:00:00Z', version: 7, refusedToday: 2, blockedToday: 0 })])
    expect(screen.getByText('Recepção ligada')).not.toBeNull()
    expect(screen.getByText(/colada à mão/)).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Editar lista' })).not.toBeNull()
  })
})
