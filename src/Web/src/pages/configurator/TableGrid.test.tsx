import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { TableDoc } from '@/api/generated/model'
import { newTable } from './configurator'
import { TableGrid } from './TableGrid'

const table = (rows: string[][]): TableDoc => ({ ...newTable('Perfis', 'Range', []), rows })

function setup(rows: string[][], extra: Partial<React.ComponentProps<typeof TableGrid>> = {}) {
  const props = {
    table: table(rows), label: 'Linhas da tabela Perfis', readOnly: false, errors: new Map<string, string>(), items: new Map(), searchItems: async () => [],
    onCell: vi.fn(), onPickItem: vi.fn(), onPaste: vi.fn(), onActiveRow: vi.fn(), ...extra,
  }
  render(<TableGrid {...props} />)
  return props
}

describe('grade da tabela técnica (CA 24)', () => {
  it('tem role grid, cabeçalhos de coluna e só uma célula na ordem de Tab', () => {
    setup([['1000', '5'], ['2000', '']])
    expect(screen.getByRole('grid', { name: 'Linhas da tabela Perfis' })).toBeTruthy()
    expect(screen.getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['#', 'AtéAté', 'ValorValor'])
    const cells = screen.getAllByRole('gridcell')
    expect(cells.filter((c) => c.getAttribute('tabindex') === '0')).toHaveLength(1)
  })

  it('as setas movem a célula em foco', () => {
    setup([['1000', '5'], ['2000', '6']])
    const first = screen.getAllByRole('gridcell')[0]
    first.focus()
    fireEvent.keyDown(first, { key: 'ArrowRight' })
    expect(document.activeElement).toBe(screen.getAllByRole('gridcell')[1])
    fireEvent.keyDown(document.activeElement as Element, { key: 'ArrowDown' })
    expect(document.activeElement).toBe(screen.getAllByRole('gridcell')[3])
  })

  it('Enter edita, Enter grava com vírgula normalizada e Esc cancela', () => {
    const props = setup([['1000', '5']])
    const cell = screen.getAllByRole('gridcell')[0]
    cell.focus()
    fireEvent.keyDown(cell, { key: 'Enter' })
    const editor = screen.getByRole('textbox', { name: /Até, linha 1/ })
    fireEvent.change(editor, { target: { value: '1.500,5' } })
    fireEvent.keyDown(editor, { key: 'Enter' })
    expect(props.onCell).toHaveBeenCalledWith(0, 0, '1500.5')

    const again = screen.getAllByRole('gridcell')[0]
    fireEvent.keyDown(again, { key: 'F2' })
    fireEvent.change(screen.getByRole('textbox', { name: /Até, linha 1/ }), { target: { value: '9' } })
    fireEvent.keyDown(screen.getByRole('textbox', { name: /Até, linha 1/ }), { key: 'Escape' })
    expect(props.onCell).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('textbox')).toBeNull()
  })

  it('o erro da célula é anunciado por aria-invalid e descrição, e o valor vazio mostra o texto', () => {
    setup([['1000', '']], { errors: new Map([['0:0', 'A coluna Até precisa crescer a cada linha.']]) })
    const cell = screen.getAllByRole('gridcell')[0]
    expect(cell.getAttribute('aria-invalid')).toBe('true')
    const described = document.getElementById(cell.getAttribute('aria-describedby') ?? '')
    expect(described?.textContent).toBe('A coluna Até precisa crescer a cada linha.')
    expect(screen.getByText('Valor não cadastrado')).toBeTruthy()
  })

  it('Ctrl+V cola a partir da célula em foco e a grade só leitura não edita', () => {
    const props = setup([['1000', '5'], ['2000', '6']])
    const cell = screen.getAllByRole('gridcell')[3]
    cell.focus()
    fireEvent.paste(cell, { clipboardData: { getData: () => '7\t8' } })
    expect(props.onPaste).toHaveBeenCalledWith(1, 1, '7\t8')
  })

  it('só leitura: Enter não abre o editor', () => {
    setup([['1000', '5']], { readOnly: true })
    const cell = screen.getAllByRole('gridcell')[0]
    cell.focus()
    fireEvent.keyDown(cell, { key: 'Enter' })
    expect(screen.queryByRole('textbox')).toBeNull()
  })
})
