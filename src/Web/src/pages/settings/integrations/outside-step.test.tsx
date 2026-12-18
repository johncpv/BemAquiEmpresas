import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import * as api from '@/api/generated/bemaqui'
import * as http from '@/api/http'
import type { HelpDocument, IntegrationStepState } from '@/api/generated/model'
import { OutsideStepActions } from './OutsideStep'
import { businessToday, chaseText, firstLink, pendingFieldsText, sectionItems, stepMark, waitText } from './overview'

vi.mock('@/api/generated/bemaqui', async (original) => ({
  ...(await original<typeof import('@/api/generated/bemaqui')>()),
  useMarkInterOutsideStep: vi.fn(),
  useUndoInterOutsideStep: vi.fn(),
  useMarkFiscalOutsideStep: vi.fn(),
  useUndoFiscalOutsideStep: vi.fn(),
}))

vi.mock('@/api/http', async (original) => ({
  ...(await original<typeof import('@/api/http')>()),
  apiDownload: vi.fn(() => Promise.resolve()),
}))

const help: HelpDocument = {
  key: 'configuracoes-integracoes-inter', title: 'Banco Inter', route: '/x', tab: null, isDefault: true, module: 'settings', feature: null,
  sections: [
    { title: 'Marque no Inter', body: '- **Cobrança** (boleto com Pix): Emitir, Cancelar, Consultar.\n- **Extrato e Saldo**: Consultar.' },
    { title: 'Não marque no Inter', body: '- **Pagamentos**: o sistema não paga.' },
    { title: 'Internet Banking do Inter', body: 'Peça no [Internet Banking do Inter](https://contadigital.inter.co/), pelo computador.' },
    { title: 'Texto para cobrar o Inter', body: 'Olá. Em __/__/____ pedimos a integração "________".' },
  ],
} as HelpDocument

function setup(step: IntegrationStepState, steps: IntegrationStepState[] = [step], canAct = true, integration: 'inter' | 'fiscal' = 'inter') {
  const mark = vi.fn()
  const undo = vi.fn()
  const idle = { mutate: vi.fn(), isPending: false, error: null } as never
  const fiscal = integration === 'fiscal'
  vi.mocked(api.useMarkInterOutsideStep).mockReturnValue(fiscal ? idle : ({ mutate: mark, isPending: false, error: null } as never))
  vi.mocked(api.useUndoInterOutsideStep).mockReturnValue(fiscal ? idle : ({ mutate: undo, isPending: false, error: null } as never))
  vi.mocked(api.useMarkFiscalOutsideStep).mockReturnValue(fiscal ? ({ mutate: mark, isPending: false, error: null } as never) : idle)
  vi.mocked(api.useUndoFiscalOutsideStep).mockReturnValue(fiscal ? ({ mutate: undo, isPending: false, error: null } as never) : idle)
  const client = new QueryClient()
  render(
    <QueryClientProvider client={client}>
      <OutsideStepActions integration={integration} step={step} steps={steps} accountId={fiscal ? null : 'conta-1'} canAct={canAct} help={help} />
    </QueryClientProvider>,
  )
  return { mark, undo }
}

describe('checklist do Inter: regras (ITG-03)', () => {
  it('passo de fora anotável marca feito ou a fazer; sem valor continua "de fora"', () => {
    expect(stepMark({ code: 'bank_request', origin: 'Outside', done: true })).toBe('done')
    expect(stepMark({ code: 'bank_request', origin: 'Outside', done: false })).toBe('pending')
    expect(stepMark({ code: 'accountant', origin: 'Outside', done: null })).toBe('outside')
  })

  it('textos da ajuda: listas, link, cobrança com a data do pedido e a espera', () => {
    expect(sectionItems(help, 'Marque no Inter')).toHaveLength(2)
    expect(firstLink(help.sections[2].body)).toEqual({ label: 'Internet Banking do Inter', href: 'https://contadigital.inter.co/' })
    expect(chaseText(help.sections[3].body, '2026-12-01')).toContain('Em 01/12/2026 pedimos')
    expect(waitText({ businessDays: 1, limit: 30, chase: false, overdue: false })).toBe('Pedido ao Inter há 1 dia útil; o Inter informa até 30.')
    expect(waitText({ businessDays: 31, limit: 30, chase: true, overdue: true })).toContain('Passou do prazo')
    expect(businessToday(new Date('2026-12-18T02:00:00Z'))).toBe('2026-12-17')
  })
})

describe('checklist do Inter: passo de fora (ITG-03 CA 2 a 4)', () => {
  it('a anotar: Marque e Não marque, link e "Marcar como feito" com a data da conta', () => {
    const { mark } = setup({ code: 'bank_request', origin: 'Outside', done: false })
    expect(screen.getByText('Não marque')).toBeTruthy()
    expect(screen.getByRole('link', { name: /Internet Banking do Inter/ }).getAttribute('href')).toBe('https://contadigital.inter.co/')
    fireEvent.click(screen.getByRole('button', { name: 'Marcar como feito' }))
    const input = screen.getByLabelText('Pedi ao Inter em') as HTMLInputElement
    expect(input.max).toBe(businessToday())
    fireEvent.change(input, { target: { value: '2026-12-01' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar anotação' }))
    expect(mark).toHaveBeenCalledWith({ stepKey: 'bank_request', data: { bankAccountId: 'conta-1', doneOn: '2026-12-01' } })
  })

  it('anotado mostra a data e desfaz pela conta', () => {
    const { undo } = setup({ code: 'bank_request', origin: 'Outside', done: true, doneOn: '2026-12-01' })
    expect(screen.getByText(/Pedi ao Inter em/).textContent).toContain('01/12/2026')
    fireEvent.click(screen.getByRole('button', { name: 'Desfazer' }))
    expect(undo).toHaveBeenCalledWith({ stepKey: 'bank_request', params: { bankAccountId: 'conta-1' } })
  })

  it('espera com 15 dias úteis traz o texto para copiar; vencida vira alerta', () => {
    const request: IntegrationStepState = { code: 'bank_request', origin: 'Outside', done: true, doneOn: '2026-11-02' }
    setup({ code: 'bank_approval', origin: 'Outside', done: false, wait: { businessDays: 31, limit: 30, chase: true, overdue: true } }, [request])
    expect(screen.getByRole('alert').textContent).toContain('31 dias úteis')
    expect(screen.getByText(/Em 02\/11\/2026 pedimos/)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Copiar texto' })).toBeTruthy()
  })

  it('quem só vê enxerga a anotação, sem botões', () => {
    setup({ code: 'bank_files', origin: 'Outside', done: true, doneOn: '2026-12-10' }, undefined, false)
    expect(screen.getByText(/Baixei em/)).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
  })
})

describe('checklist do fiscal: passos de fora (ITG-04)', () => {
  it('contadora: quantos campos faltam e "Baixar para a contadora"', () => {
    setup({ code: 'accountant', origin: 'Outside', done: false, pending: 3 }, undefined, true, 'fiscal')
    expect(screen.getByText('Faltam 3 campos a conferir com a contadora.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Baixar para a contadora' }))
    expect(http.apiDownload).toHaveBeenCalledWith(api.getExportFiscalSettingsPdfUrl(), 'configuracao-fiscal-para-a-contadora.pdf')
    expect(pendingFieldsText(1)).toBe('Falta 1 campo a conferir')
  })

  it('anota só com a data (sem conta) e desfaz pelo passo', () => {
    const { mark } = setup({ code: 'certificate_a1', origin: 'Outside', done: false }, undefined, true, 'fiscal')
    fireEvent.click(screen.getByRole('button', { name: 'Marcar como feito' }))
    fireEvent.change(screen.getByLabelText('Comprei o A1 em'), { target: { value: '2026-12-01' } })
    fireEvent.click(screen.getByRole('button', { name: 'Salvar anotação' }))
    expect(mark).toHaveBeenCalledWith({ stepKey: 'certificate_a1', data: { doneOn: '2026-12-01' } })
  })

  it('anotado mostra a data e desfaz pelo passo, sem conta', () => {
    const { undo } = setup({ code: 'cnae', origin: 'Outside', done: true, doneOn: '2026-12-01' }, undefined, true, 'fiscal')
    expect(screen.getByText(/Conferi o CNAE em/).textContent).toContain('01/12/2026')
    fireEvent.click(screen.getByRole('button', { name: 'Desfazer' }))
    expect(undo).toHaveBeenCalledWith({ stepKey: 'cnae' })
  })

  it('quem só vê enxerga quantos faltam, sem botões', () => {
    setup({ code: 'accountant', origin: 'Outside', done: false, pending: 2 }, undefined, false, 'fiscal')
    expect(screen.getByText('Faltam 2 campos a conferir com a contadora.')).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
  })
})
