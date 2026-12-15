import { act, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AnalysisView, FormulaFunctionDoc } from '@/api/generated/model'
import { RuleProvider, type FormulaServices, type RuleContextValue } from '../rule-context'
import { FormulaEditor } from './FormulaEditor'

const functions: FormulaFunctionDoc[] = [
  { name: 'MAXIMO', signature: 'MAXIMO(a; b; …)', summary: 'O maior entre 2 e 8 números.', example: 'MAXIMO(largura; 500)', resultType: 'Number' },
  { name: 'SE', signature: 'SE(condição; então; senão)', summary: 'Escolhe um resultado.', example: 'SE(a > 1; 2; 1)', resultType: 'Any' },
]

const ctx: RuleContextValue = {
  scope: [
    { id: '1', kind: 'question', key: 'largura', label: 'Largura do vão', unit: 'mm', type: 'number' },
    { id: '2', kind: 'calculation', key: 'area', label: 'Área', unit: 'm²', type: 'number' },
  ],
  tables: [], searchItems: async () => [], itemLabel: () => undefined, create: async () => null, readOnly: false,
}

function Harness({ analyze, initial = '' }: { analyze: FormulaServices['analyze']; initial?: string }) {
  const [value, setValue] = useState(initial)
  return (
    <RuleProvider value={ctx}>
      <FormulaEditor label="Fórmula" value={value} onChange={setValue} services={{ functions, analyze }} />
      <output data-testid="value">{value}</output>
    </RuleProvider>
  )
}

const ok = (resultType: string, unit: string | null = null): AnalysisView => ({ isValid: true, resultType, unit, errors: [] })
const flush = async () => { await act(async () => { await vi.advanceTimersByTimeAsync(400) }) }

describe('editor da fórmula livre (CFG-02d)', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('sugere ao digitar e é operável por teclado: setas escolhem, Enter aceita, Esc fecha', () => {
    render(<Harness analyze={async () => ok('Number')} />)
    const box = screen.getByRole('combobox', { name: 'Fórmula' })

    fireEvent.change(box, { target: { value: 'a', selectionStart: 1 } })
    const options = screen.getAllByRole('option')
    expect(box.getAttribute('aria-expanded')).toBe('true')
    expect(options[0].textContent).toContain('Área')
    expect(options[0].textContent).toContain('Cálculo')
    expect(options[0].textContent).toContain('número')
    expect(options[0].textContent).toContain('m²')
    expect(options[0].getAttribute('aria-selected')).toBe('true')
    expect(box.getAttribute('aria-activedescendant')).toBe(options[0].id)

    fireEvent.keyDown(box, { key: 'ArrowDown' })
    expect(screen.getAllByRole('option')[1].getAttribute('aria-selected')).toBe('true')
    fireEvent.keyDown(box, { key: 'ArrowUp' })
    fireEvent.keyDown(box, { key: 'Enter' })
    expect(screen.getByTestId('value').textContent).toBe('area')
    expect(box.getAttribute('aria-expanded')).toBe('false')

    fireEvent.change(box, { target: { value: 'area * l', selectionStart: 8 } })
    expect(screen.getAllByRole('option').length).toBeGreaterThan(0)
    fireEvent.keyDown(box, { key: 'Escape' })
    expect(box.getAttribute('aria-expanded')).toBe('false')
    expect(screen.getByTestId('value').textContent).toBe('area * l')
  })

  it('Tab não aceita sugestão: o foco segue', () => {
    render(<Harness analyze={async () => ok('Number')} />)
    const box = screen.getByRole('combobox')
    fireEvent.change(box, { target: { value: 'lar', selectionStart: 3 } })
    fireEvent.keyDown(box, { key: 'Tab' })
    expect(screen.getByTestId('value').textContent).toBe('lar')
  })

  it('mostra a assinatura e o exemplo da função onde o cursor está', () => {
    render(<Harness analyze={async () => ok('Number')} initial="MAXIMO(largura; 500)" />)
    const box = screen.getByRole('combobox') as HTMLTextAreaElement
    fireEvent.focus(box)
    fireEvent.select(box, { target: { selectionStart: 2 } })
    box.setSelectionRange(2, 2)
    fireEvent.select(box)

    const note = screen.getByRole('note')
    expect(note.textContent).toContain('MAXIMO(a; b; …)')
    expect(note.textContent).toContain('O maior entre 2 e 8 números.')
    expect(note.textContent).toContain('Exemplo: MAXIMO(largura; 500)')
  })

  it('sem erro diz o tipo do resultado e a unidade', async () => {
    const analyze = vi.fn(async () => ok('Number', 'm'))
    render(<Harness analyze={analyze} initial="area" />)

    await flush()

    expect(analyze).toHaveBeenCalledWith('area', undefined, undefined)
    expect(screen.getByText('Resulta em número, em m')).toBeTruthy()
  })

  it('erro do servidor sublinha o trecho, escreve a mensagem em português e anuncia', async () => {
    const analyze = vi.fn(async (): Promise<AnalysisView> => ({ isValid: false, resultType: null, unit: null, errors: [{ code: 'unknown_name', message: "O nome 'largra' não existe.", start: 0, end: 6 }] }))
    const { container } = render(<Harness analyze={analyze} initial="largra * 2" />)

    await flush()

    const alert = screen.getByRole('alert')
    expect(alert.textContent).toBe("Coluna 1: O nome 'largra' não existe.")
    const underlined = container.querySelector('[aria-hidden="true"] span')
    expect(underlined?.textContent).toBe('largra')
    expect(screen.getByRole('combobox').getAttribute('aria-invalid')).toBe('true')
  })

  it('falha da análise não trava a digitação e avisa que o servidor confere ao salvar', async () => {
    render(<Harness analyze={async () => { throw new Error('rede') }} initial="area" />)

    await flush()

    expect(screen.getByText(/o servidor confere de novo/)).toBeTruthy()
  })

  it('só pede a análise depois da pausa e descarta a resposta de um texto antigo', async () => {
    const analyze = vi.fn(async (formula: string) => ok(formula === 'a' ? 'Text' : 'Number'))
    render(<Harness analyze={analyze} />)
    const box = screen.getByRole('combobox')

    fireEvent.change(box, { target: { value: 'a', selectionStart: 1 } })
    fireEvent.change(box, { target: { value: 'ar', selectionStart: 2 } })
    await flush()

    expect(analyze).toHaveBeenCalledTimes(1)
    expect(analyze).toHaveBeenCalledWith('ar', undefined, undefined)
  })
})
