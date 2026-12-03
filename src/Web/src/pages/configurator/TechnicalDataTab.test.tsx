import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { describe, expect, it, vi } from 'vitest'
import type { ConstantDoc, TableDoc } from '@/api/generated/model'
import { newConstant, newTable } from './configurator'
import { TechnicalDataTab } from './TechnicalDataTab'

vi.mock('@/api/generated/bemaqui', () => ({
  resolveConfiguratorItems: vi.fn(async ({ codes }: { codes: string[] }) => codes.filter((c) => c === 'MP-1').map(() => ({ id: 'item-1', code: 'MP-1', name: 'Chapa', unitCode: 'KG' }))),
}))

function Harness({ initialConstants = [], initialTables = [], dirty = false, onValidate = vi.fn(async () => undefined) }: { initialConstants?: ConstantDoc[]; initialTables?: TableDoc[]; dirty?: boolean; onValidate?: (ids: string[]) => Promise<unknown> }) {
  const [constants, setConstants] = useState(initialConstants)
  const [tables, setTables] = useState(initialTables)
  return (
    <TechnicalDataTab constants={constants} tables={tables} onConstants={setConstants} onTables={setTables} readOnly={false} canApprove dirty={dirty} userNames={{ u1: 'Ana' }}
      constantErrors={{}} tableErrors={new Map()} otherKeys={[]} items={new Map()} addItems={() => undefined} searchItems={async () => []} onValidate={onValidate}
      selectedTable={0} onSelectTable={() => undefined} />
  )
}

describe('aba Dados técnicos (CFG-01b)', () => {
  it('constante sem valor mostra "Valor não cadastrado" com texto, e valor novo fica "A validar" (CA 17 e 18)', async () => {
    render(<Harness initialConstants={[{ ...newConstant(), id: 'k1', key: 'perda', label: 'Perda', value: null }]} />)
    expect(screen.getByText('Valor não cadastrado')).toBeTruthy()
    fireEvent.change(screen.getByLabelText('Valor da constante 1'), { target: { value: '1,5' } })
    fireEvent.blur(screen.getByLabelText('Valor da constante 1'))
    expect(await screen.findByText('A validar')).toBeTruthy()
    expect(screen.queryByText('Valor não cadastrado')).toBeNull()
  })

  it('constante validada mostra quem e quando; mudar o valor volta a "A validar"', async () => {
    render(<Harness initialConstants={[{ ...newConstant(), id: 'k1', key: 'perda', label: 'Perda', value: 2, validationStatus: 'Validated', validatedBy: 'u1', validatedAt: '2026-12-02T12:00:00Z' }]} />)
    expect(screen.getByText(/Validado por Ana em/)).toBeTruthy()
    fireEvent.change(screen.getByLabelText('Valor da constante 1'), { target: { value: '3' } })
    fireEvent.blur(screen.getByLabelText('Valor da constante 1'))
    expect(await screen.findByText('A validar')).toBeTruthy()
  })

  it('"Marcar como validado" só vale com o rascunho salvo e com constante escolhida (CA 18)', () => {
    const constant = { ...newConstant(), id: 'k1', key: 'perda', label: 'Perda', value: 2 }
    const { rerender } = render(<Harness initialConstants={[constant]} dirty />)
    expect((screen.getByRole('button', { name: 'Marcar como validado' }) as HTMLButtonElement).disabled).toBe(true)
    rerender(<Harness initialConstants={[constant]} />)
    expect((screen.getByRole('button', { name: 'Marcar como validado' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(screen.getByLabelText('Escolher Perda para validar'))
    expect((screen.getByRole('button', { name: 'Marcar como validado' }) as HTMLButtonElement).disabled).toBe(false)
  })

  it('sem tabela, o vazio oferece "Nova tabela" e a criação já traz as colunas mínimas (CA 20)', async () => {
    render(<Harness />)
    expect(screen.getByText('Nenhuma tabela técnica ainda.')).toBeTruthy()
    fireEvent.click(screen.getAllByRole('button', { name: 'Nova tabela' })[0])
    fireEvent.change(await screen.findByLabelText('Nome'), { target: { value: 'Perfis por vão' } })
    fireEvent.click(screen.getByLabelText(/Por faixa/))
    fireEvent.click(screen.getByRole('button', { name: 'Criar tabela' }))
    expect(await screen.findByRole('button', { name: /Perfis por vão/ })).toBeTruthy()
    expect(screen.getByText('Esta tabela ainda não tem linhas.')).toBeTruthy()
    expect(screen.getByText('Ordenar pela coluna Até')).toBeTruthy()
  })

  it('"Colar da planilha" mostra os erros por célula e só aplica com zero erro (CA 23)', async () => {
    render(<Harness initialTables={[newTable('Perfis', 'Range', [])]} />)
    fireEvent.click(screen.getByRole('button', { name: 'Colar da planilha' }))
    const area = await screen.findByLabelText('Células da planilha')
    fireEvent.change(area, { target: { value: '1000\t5\n900\t6' } })
    expect(await screen.findByText(/2 linhas na prévia · 1 erro/)).toBeTruthy()
    expect(screen.getByText(/Linha 2, Até: A coluna Até precisa crescer a cada linha\./)).toBeTruthy()
    expect((screen.getByRole('button', { name: 'Substituir as linhas' }) as HTMLButtonElement).disabled).toBe(true)

    fireEvent.change(area, { target: { value: '1000\t5\n2000\t6,5' } })
    await waitFor(() => expect(screen.getByText(/2 linhas na prévia · sem erros/)).toBeTruthy())
    fireEvent.click(screen.getByRole('button', { name: 'Substituir as linhas' }))
    expect(await screen.findByRole('grid')).toBeTruthy()
    expect(screen.getByText('6,5')).toBeTruthy()
  })

  it('item na planilha é achado pelo código e o que não existe vira erro na célula', async () => {
    render(<Harness initialTables={[{ ...newTable('Chapas', 'Exact', []), columns: [{ id: null, key: 'item', label: 'Item', kind: 'Item', role: 'Lookup', unitLabel: null }, { id: null, key: 'valor', label: 'Valor', kind: 'Number', role: 'Value', unitLabel: null }] }]} />)
    fireEvent.click(screen.getByRole('button', { name: 'Colar da planilha' }))
    fireEvent.change(await screen.findByLabelText('Células da planilha'), { target: { value: 'MP-1\t2\nXX-9\t3' } })
    expect(await screen.findByText('Item não encontrado pelo código.')).toBeTruthy()
    expect(screen.getByText('MP-1 · Chapa')).toBeTruthy()
  })
})
