import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ConfigurationView, ValidationPreview } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ValidateDialog } from './ValidateDialog'

const api = vi.hoisted(() => ({ preview: vi.fn(), validate: vi.fn() }))
vi.mock('@/api/generated/bemaqui', async () => {
  const { useQuery } = await import('@tanstack/react-query')
  return {
    useGetConfigurationValidationPreview: (id: string) => useQuery({ queryKey: ['preview', id], queryFn: () => api.preview() }),
    validateConfiguration: (...args: unknown[]) => api.validate(...args),
  }
})
vi.mock('@/components/ui/messages', () => ({ notifySuccess: vi.fn(), notifyError: vi.fn() }))

const preview = (over: Partial<ValidationPreview> = {}): ValidationPreview => ({
  version: 7, canValidate: true, issues: [], adjustments: ['Linha 2: calculado A × 12 → ajustado A × 14 (Perda)'], estimatedLabels: ['Altura'], alerts: ['Acima de 3000 pede reforço.'],
  lineCount: 230, bomMaxLines: 200, responsibleRegister: null, responsibilityNotice: 'Aviso da empresa.', declaration: 'Declaro que conferi este memorial. Ele não substitui o projeto nem a ART.', ...over,
})
const view = { id: 'm1', number: 'CFG-2026-0001', revision: 0, version: 7 } as ConfigurationView

const renderDialog = (refresh = vi.fn(async () => {}), onClose = vi.fn()) => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><ValidateDialog view={view} onClose={onClose} refresh={refresh} /></QueryClientProvider>)
  return { refresh, onClose }
}

describe('Validar memorial (CFG-03a)', () => {
  beforeEach(() => { api.preview.mockReset(); api.validate.mockReset() })

  it('mostra ajustes, estimativas, alertas, o teto da OS e a falta de registro, e só valida com a declaração marcada', async () => {
    api.preview.mockResolvedValue(preview())
    api.validate.mockResolvedValue({})
    const { onClose } = renderDialog()
    expect(await screen.findByText(/calculado A × 12/)).toBeTruthy()
    expect(screen.getByText(/Medidas estimadas.*Altura/)).toBeTruthy()
    expect(screen.getByText(/aceita até 200/)).toBeTruthy()
    expect(screen.getByText(/Sem registro profissional no cadastro/)).toBeTruthy()
    const button = screen.getByRole('button', { name: 'Validar memorial' }) as HTMLButtonElement
    expect(button.disabled).toBe(true)
    fireEvent.click(screen.getByLabelText(/Declaro que conferi/))
    fireEvent.change(screen.getByLabelText(/Observação/), { target: { value: 'Conferido.' } })
    fireEvent.click(button)
    await waitFor(() => expect(api.validate).toHaveBeenCalledWith('m1', { version: 7, notes: 'Conferido.' }))
    await waitFor(() => expect(onClose).toHaveBeenCalled())
  })

  it('lista mudou: mantém a observação e oferece "Ver o que mudou"; pendência: leva ao primeiro problema', async () => {
    api.preview.mockResolvedValue(preview())
    api.validate.mockRejectedValueOnce(new ApiError(409, { detail: 'A lista mudou desde que você abriu. Veja o que mudou antes de seguir.', code: 'concurrency_conflict' }))
    const { refresh, onClose } = renderDialog()
    fireEvent.click(await screen.findByLabelText(/Declaro que conferi/))
    fireEvent.change(screen.getByLabelText(/Observação/), { target: { value: 'Minha observação' } })
    fireEvent.click(screen.getByRole('button', { name: 'Validar memorial' }))
    expect(await screen.findByText(/A lista mudou desde que você abriu/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Ver o que mudou' }))
    await waitFor(() => expect(refresh).toHaveBeenCalled())
    expect((screen.getByLabelText(/Observação/) as HTMLTextAreaElement).value).toBe('Minha observação')

    api.validate.mockRejectedValueOnce(new ApiError(409, { detail: 'Resolva as pendências antes de validar.', code: 'configuration_has_pending', issues: [{ kind: 'line', title: 'Fora das regras na linha 3', lineId: 'l3' }] }))
    fireEvent.click(screen.getByRole('button', { name: 'Validar memorial' }))
    expect(await screen.findByText('Fora das regras na linha 3')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Ir ao primeiro problema' }))
    expect(onClose).toHaveBeenCalled()
  })
})
