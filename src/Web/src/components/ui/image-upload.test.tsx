import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/api/http'
import * as fit from '@/lib/image-fit'

const fitImage = vi.hoisted(() => vi.fn())
vi.mock('@/lib/image-fit', async (original) => ({ ...(await original<typeof import('@/lib/image-fit')>()), fitImage }))
import { ImageUpload } from './image-upload'

afterEach(() => {
  cleanup()
  fitImage.mockReset()
})

beforeEach(() => {
  URL.revokeObjectURL = vi.fn()
})

const fitted = (): fit.FittedImage => ({
  file: new File([new Uint8Array(186_000)], 'logo.png', { type: 'image/png' }),
  url: 'blob:ajustada', width: 1024, height: 410, originalBytes: 1_887_437, originalWidth: 4000, originalHeight: 1600,
})

function choose(file = new File(['x'], 'logo.svg', { type: 'image/svg+xml' })) {
  const input = document.querySelector('input[type="file"]') as HTMLInputElement
  fireEvent.change(input, { target: { files: [file] } })
}

describe('ImageUpload (UX-01)', () => {
  it('sem imagem mostra o quadro vazio e o botão de enviar; sem permissão, só a imagem', () => {
    const { rerender } = render(<ImageUpload preset="logo" noun="logo" currentAlt="Logo" canEdit onUpload={vi.fn()} />)
    expect(screen.getByText('Sem logo')).toBeTruthy()
    expect(screen.getByText('Enviar logo')).toBeTruthy()
    rerender(<ImageUpload preset="logo" noun="logo" currentAlt="Logo atual" currentUrl="/logo.png" canEdit={false} onUpload={vi.fn()} />)
    expect(screen.getByAltText('Logo atual')).toBeTruthy()
    expect(screen.queryByText('Trocar logo')).toBeNull()
  })

  it('ajusta, mostra a prévia nos dois temas com antes e depois, e só envia ao salvar', async () => {
    fitImage.mockResolvedValue(fitted())
    const onUpload = vi.fn().mockResolvedValue(undefined)
    render(<ImageUpload preset="logo" noun="logo" currentAlt="Logo" canEdit onUpload={onUpload} />)
    choose()
    expect(await screen.findByText('Prévia do logo')).toBeTruthy()
    expect(screen.getByAltText('Prévia no tema claro').closest('div')!.className).toContain('bg-preview-light')
    expect(screen.getByAltText('Prévia no tema escuro').closest('div')!.className).toContain('bg-preview-dark')
    expect(screen.getByTestId('image-fit-summary').textContent).toBe('1,8 MB · 4000 × 1600 px → 182 KB · 1024 × 410 px')
    expect(onUpload).not.toHaveBeenCalled()
    fireEvent.click(screen.getByText('Salvar logo'))
    await waitFor(() => expect(onUpload).toHaveBeenCalledWith(expect.objectContaining({ name: 'logo.png' })))
    await waitFor(() => expect(screen.queryByText('Prévia do logo')).toBeNull())
  })

  it('cancelar fecha sem enviar; erro do servidor fica na prévia', async () => {
    fitImage.mockResolvedValue(fitted())
    const onUpload = vi.fn().mockRejectedValue(new ApiError(422, { title: 'A imagem passa de 1 megapixels e não foi aceita. Reduza a imagem e envie de novo.' }))
    render(<ImageUpload preset="logo" noun="logo" currentAlt="Logo" canEdit onUpload={onUpload} />)
    choose()
    fireEvent.click(await screen.findByText('Cancelar'))
    await waitFor(() => expect(screen.queryByText('Prévia do logo')).toBeNull())
    expect(onUpload).not.toHaveBeenCalled()
    choose()
    fireEvent.click(await screen.findByText('Salvar logo'))
    expect((await screen.findByRole('alert')).textContent).toContain('não foi aceita')
    expect(screen.getByText('Prévia do logo')).toBeTruthy()
  })

  it('arquivo que o navegador não lê: mensagem do que fazer e nada é enviado', async () => {
    fitImage.mockRejectedValue(new Error('x'))
    const onUpload = vi.fn()
    render(<ImageUpload preset="photo" noun="foto" currentAlt="Foto" canEdit onUpload={onUpload} />)
    choose(new File(['x'], 'nota.pdf', { type: 'application/pdf' }))
    expect((await screen.findByRole('alert')).textContent).toBe(fit.UNREADABLE_IMAGE)
    expect(onUpload).not.toHaveBeenCalled()
  })

  it('bloqueio explicado e chip de verificação pendente', () => {
    render(<ImageUpload preset="logo" noun="logo" currentAlt="Logo" canEdit pending blockedReason="Salve os dados da empresa para enviar o logo." onUpload={vi.fn()} />)
    expect(screen.getByText('Salve os dados da empresa para enviar o logo.')).toBeTruthy()
    expect(screen.getByText('Aguardando verificação')).toBeTruthy()
    expect(document.querySelector('input[type="file"]')).toBeNull()
  })
})
