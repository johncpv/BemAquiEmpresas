import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import type { PaymentTermDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { Field } from '@/components/form/form'
import type { NavModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { renderWithRouter } from '@/test-utils'
import { QuickCreate } from './QuickCreate'
import { useQuickCreate } from './use-quick-create'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  createPaymentTerm: vi.fn(),
  previewPaymentTerm: vi.fn(),
}))

// O corpo é lazy e a primeira importação (com o cliente gerado) é lenta com a máquina carregada: carrega antes, fora do tempo de cada teste.
beforeAll(async () => {
  await import('./bodies/QuickPaymentTerm')
}, 120_000)

afterEach(() => {
  cleanup()
  vi.mocked(api.createPaymentTerm).mockReset()
})

const module = (code: string, actions: string[]) =>
  ({ code, name: code, area: 'Financeiro', released: true, enabled: true, actions, slug: code, aliases: [], path: '/', icon: () => null, tabs: [], locked: false }) as unknown as NavModule

const nav = (actions: string[]): NavigationValue => ({
  areas: [], all: [module('finance', actions)], tenantName: 'Empresa A', status: 'ready', isOwner: false,
  retry: () => undefined, vocabulary: {}, areaLabels: {},
})

const saved: PaymentTermDetail = { id: 'cond-1', name: '30/60 dias', installments: [{ days: 30, percent: 50 }, { days: 60, percent: 50 }], isActive: true } as unknown as PaymentTermDetail

/** O "formulário de baixo": um campo já digitado e a condição escolhida pelo cadastro rápido (botão ao lado do rótulo). */
function Host() {
  const [description, setDescription] = useState('Compra de cabos')
  const [term, setTerm] = useState<string>('')
  return (
    <div>
      <label>Descrição<input value={description} onChange={(e) => setDescription(e.target.value)} /></label>
      <Field label="Condição de pagamento" action={<QuickCreate kind="paymentTerm" onCreated={(o) => setTerm(o.label)} />}>
        {(p) => <output {...p}>{term || 'Nenhuma'}</output>}
      </Field>
    </div>
  )
}

/** A busca com "Cadastrar condição '{termo}'" no fim (Combobox). */
function ComboHost() {
  const [term, setTerm] = useState<ComboOption | null>(null)
  const quick = useQuickCreate('paymentTerm', (o) => setTerm({ id: o.id, label: o.label }))
  return (
    <>
      <Combobox aria-label="Condição" queryKey={['teste-condicoes']} search={async () => []} selected={term} onChange={setTerm} onCreate={quick.onCreate} createLabel={quick.createLabel} />
      {quick.panel}
    </>
  )
}

function renderHost(actions: string[], ui: () => React.ReactNode = () => <Host />) {
  vi.mocked(api.previewPaymentTerm).mockResolvedValue([] as never)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return renderWithRouter(() => (
    <QueryClientProvider client={client}>
      <NavigationContext.Provider value={nav(actions)}>{ui()}</NavigationContext.Provider>
    </QueryClientProvider>
  ))
}

describe('Cadastro rápido no próprio formulário (UX-02a)', () => {
  it('abre no painel, salva pelo mesmo formulário, seleciona o novo e não mexe no formulário de baixo (CA 1 a 3 e 5)', async () => {
    vi.mocked(api.createPaymentTerm).mockResolvedValue(saved)
    renderHost(['view', 'create'])
    fireEvent.click(await screen.findByRole('button', { name: 'Nova condição' }))

    // O corpo é lazy: a primeira abertura carrega o módulo (enquanto isso, o painel mostra o carregando).
    const dialog = await screen.findByRole('dialog', { name: 'Nova condição de pagamento' }, { timeout: 10_000 })
    const name = await screen.findByRole('textbox', { name: /Nome/ })
    await waitFor(() => expect(document.activeElement).toBe(name))
    expect(dialog.contains(name)).toBe(true)

    fireEvent.change(name, { target: { value: '30/60 dias' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar condição' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(api.createPaymentTerm).toHaveBeenCalledWith({ name: '30/60 dias', installments: [{ days: 30, percent: 100 }] })
    expect(screen.getByText('30/60 dias')).toBeTruthy()
    expect((screen.getByRole('textbox', { name: 'Descrição' }) as HTMLInputElement).value).toBe('Compra de cabos')
  })

  it('a mesma validação da tela de cadastro: sem nome, não chama a API e o painel fica aberto (CA 2)', async () => {
    renderHost(['view', 'create'])
    fireEvent.click(await screen.findByRole('button', { name: 'Nova condição' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Salvar condição' }))
    expect(await screen.findByText('Informe o nome da condição.')).toBeTruthy()
    expect(api.createPaymentTerm).not.toHaveBeenCalled()
    expect(screen.getByRole('dialog')).toBeTruthy()
  })

  it('erro do servidor (ex.: 403) aparece no painel, que continua aberto (CA 4 e 7)', async () => {
    vi.mocked(api.createPaymentTerm).mockRejectedValue(new ApiError(403, { title: 'Você não tem permissão para esta ação.', code: 'forbidden' } as never))
    renderHost(['view', 'create'])
    fireEvent.click(await screen.findByRole('button', { name: 'Nova condição' }))
    fireEvent.change(await screen.findByRole('textbox', { name: /Nome/ }), { target: { value: 'À vista' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar condição' }))
    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByRole('dialog')).toBeTruthy()
    expect(screen.getByText('Nenhuma')).toBeTruthy()
  })

  it('sem a ação de criar do módulo, o botão não aparece (CA 4)', async () => {
    renderHost(['view', 'edit'])
    expect(await screen.findByText('Condição de pagamento')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Nova condição' })).toBeNull()
  })

  it('Esc com alteração pergunta antes de fechar; "Descartar" fecha sem gravar (CA 6)', async () => {
    renderHost(['view', 'create'])
    fireEvent.click(await screen.findByRole('button', { name: 'Nova condição' }))
    const name = await screen.findByRole('textbox', { name: /Nome/ })
    fireEvent.change(name, { target: { value: 'Entrada + 30' } })
    fireEvent.keyDown(name, { key: 'Escape' })
    expect(await screen.findByText('Há alterações não salvas')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Descartar' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(api.createPaymentTerm).not.toHaveBeenCalled()
  })

  it('na busca, "Cadastrar condição" leva o termo digitado como nome e seleciona o novo (CA 1 e 2)', async () => {
    vi.mocked(api.createPaymentTerm).mockResolvedValue({ ...saved, name: 'Entrada + 30' })
    renderHost(['view', 'create'], () => <ComboHost />)
    fireEvent.click(await screen.findByRole('combobox', { name: 'Condição' }))
    fireEvent.change(await screen.findByPlaceholderText('Digite para buscar'), { target: { value: 'Entrada + 30' } })
    fireEvent.click(await screen.findByText(/Cadastrar condição "Entrada \+ 30"/))

    const name = await screen.findByRole('textbox', { name: /Nome/ }) as HTMLInputElement
    expect(name.value).toBe('Entrada + 30')
    fireEvent.click(screen.getByRole('button', { name: 'Salvar condição' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screen.getByRole('combobox', { name: 'Condição' }).textContent).toContain('Entrada + 30')
  })
})
