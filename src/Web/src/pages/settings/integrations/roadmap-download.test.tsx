import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import * as http from '@/api/http'
import { RoadmapDownload } from './RoadmapDownload'
import { hasRoadmap } from './overview'

vi.mock('@/api/http', async (original) => ({
  ...(await original<typeof import('@/api/http')>()),
  apiDownload: vi.fn(),
}))

describe('Baixar roteiro (ITG-06)', () => {
  it('só os checklists têm roteiro', () => {
    expect(['inter', 'fiscal', 'conecta', 'whatsapp'].every(hasRoadmap)).toBe(true)
    expect(hasRoadmap('events')).toBe(false)
    const { container } = render(<RoadmapDownload integration="events" />)
    expect(container.innerHTML).toBe('')
  })

  it('baixa o PDF da conta do Inter, com o estado de carregando', async () => {
    let finish: () => void = () => undefined
    vi.mocked(http.apiDownload).mockImplementationOnce(() => new Promise<void>((resolve) => (finish = resolve)))
    render(<RoadmapDownload integration="inter" accountId="conta-1" />)

    fireEvent.click(screen.getByRole('button', { name: 'Baixar roteiro' }))

    const busy = await screen.findByRole('button', { name: 'Gerando o roteiro…' })
    expect((busy as HTMLButtonElement).disabled).toBe(true)
    const [url, fileName, options] = vi.mocked(http.apiDownload).mock.calls[0]
    expect(url).toBe('/api/v1/settings/integrations/inter/roadmap-pdf?subjectId=conta-1')
    // B3: o nome vem do Content-Disposition (com o apelido da conta); este é só o de reserva.
    expect(options).toEqual({ serverFileName: true })
    expect(fileName).toMatch(/^roteiro-inter-\d{4}-\d{2}-\d{2}\.pdf$/)
    finish()
    expect(((await screen.findByRole('button', { name: 'Baixar roteiro' })) as HTMLButtonElement).disabled).toBe(false)
  })

  it('sem conta, a URL vai sem o subjectId; o erro aparece com o que fazer', async () => {
    vi.mocked(http.apiDownload).mockRejectedValueOnce(new Error('rede'))
    render(<RoadmapDownload integration="fiscal" />)

    fireEvent.click(screen.getByRole('button', { name: 'Baixar roteiro' }))

    expect((await screen.findByRole('alert')).textContent).toBe('O roteiro não foi gerado. Verifique a conexão e tente de novo.')
    expect(vi.mocked(http.apiDownload).mock.calls.at(-1)?.[0]).toBe('/api/v1/settings/integrations/fiscal/roadmap-pdf')
  })
})
