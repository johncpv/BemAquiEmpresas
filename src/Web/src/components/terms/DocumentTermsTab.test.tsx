import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { DocumentTermsView } from '@/api/generated/model'
import { renderWithRouter } from '@/test-utils'
import { DocumentTermsTab } from './DocumentTermsTab'
import { TERMS_COPY } from './DocumentTermsTabs'

vi.mock('@/pages/settings/use-can-settings', () => ({ useCanSettings: () => false }))

const base: DocumentTermsView = {
  documentType: 'purchase_order', section: 'Condições gerais de compra', templateId: null, templateName: null, templateRevision: null, text: null,
  blocks: [], missingFields: [], frozen: false, editable: true, options: [], fields: [], version: 7,
}

function renderTab(view: DocumentTermsView, save = vi.fn()) {
  const client = new QueryClient()
  renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <DocumentTermsTab query={{ isPending: false, isError: false, data: view, refetch: () => {} }} queryKey={['t']} save={save} preview={vi.fn()} previewKey={['p']}
        copy={TERMS_COPY.purchaseOrder} />
    </QueryClientProvider>
  ))
  return save
}

describe('DocumentTermsTab (COM-10b)', () => {
  it('vazio com modelo padrão oferece usar o modelo e grava com a versão do documento', async () => {
    const save = vi.fn().mockResolvedValue({ ...base, version: 8 })
    renderTab({ ...base, options: [{ id: 'm1', name: 'Compras', profile: null, isDefault: true, revision: 1 }] }, save)
    fireEvent.click(await screen.findByRole('button', { name: 'Usar o modelo Compras' }))
    await waitFor(() => expect(save).toHaveBeenCalledWith({ templateId: 'm1', text: null, version: 7 }))
  })

  it('congelado é só leitura, com o chip e o texto montado', async () => {
    renderTab({ ...base, frozen: true, editable: false, text: 'x', blocks: [{ kind: 'Paragraph', number: null, spans: [{ text: 'Entregar em 10 dias', bold: false }] }] })
    expect(await screen.findByText('Congelado na aprovação')).toBeDefined()
    expect(screen.getByText('Entregar em 10 dias')).toBeDefined()
    expect(screen.queryByRole('button', { name: 'Salvar texto' })).toBeNull()
  })

  it('fora do estado editável e sem texto explica o motivo', async () => {
    renderTab({ ...base, editable: false })
    expect(await screen.findByText(TERMS_COPY.purchaseOrder.readOnlyReason)).toBeDefined()
    expect(screen.getByText('Sem termos neste pedido.')).toBeDefined()
  })
})
