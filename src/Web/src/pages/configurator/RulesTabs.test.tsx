import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { CheckDoc, LineDoc } from '@/api/generated/model'
import { CalculationsTab } from './CalculationsTab'
import { ChecksTab } from './ChecksTab'
import { MaterialRulesTab } from './MaterialRulesTab'
import { RuleProvider } from './rule-context'

const ctxValue = { scope: [], tables: [], searchItems: async () => [], itemLabel: () => undefined, create: async () => null, readOnly: false }
const noInsights = { usage: [], lines: [] }
const wrap = (node: React.ReactNode) => render(<RuleProvider value={ctxValue}>{node}</RuleProvider>)

describe('abas de regras (CFG-02a)', () => {
  it('Cálculos vazio explica e oferece o primeiro cálculo', () => {
    wrap(<CalculationsTab variables={[]} onChange={vi.fn()} kinds={undefined} insights={noInsights} otherKeys={[]} serverErrors={{}} readOnly={false} onGo={vi.fn()} onDelete={vi.fn()} />)
    expect(screen.getByText('Nenhum cálculo ainda.')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Novo cálculo' })).toBeTruthy()
  })

  it('Cálculos em só leitura não oferece criar nem editar', () => {
    wrap(<CalculationsTab variables={[]} onChange={vi.fn()} kinds={undefined} insights={noInsights} otherKeys={[]} serverErrors={{}} readOnly onGo={vi.fn()} onDelete={vi.fn()} />)
    expect(screen.queryByRole('button', { name: 'Novo cálculo' })).toBeNull()
  })

  it('Regras de material sem Produto manda começar por ele e não oferece regra ainda', () => {
    wrap(<MaterialRulesTab product={null} lines={[]} onProduct={vi.fn()} onLines={vi.fn()} kinds={undefined} insights={noInsights} serverErrors={{}} readOnly={false} />)
    expect(screen.getByRole('button', { name: 'Definir o Produto' })).toBeTruthy()
    expect(screen.getByText('Comece pelo Produto deste configurador.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Adicionar a primeira regra de material' })).toBeNull()
  })

  it('a regra de material mostra a frase, o chip Com erro e o aviso de item repetido', () => {
    const line: LineDoc = {
      id: 'l1', groupName: 'Trilhos', item: { ruleKind: 'FixedItem', phrase: 'Trilho T89', issues: [{ code: 'x', message: 'O item não existe mais.' }] },
      quantity: { ruleKind: 'Fixed', phrase: '4' }, when: null,
    }
    const insights = { usage: [], lines: [{ id: 'l1', itemRepeats: 2, scrapMismatch: true }] }
    wrap(<MaterialRulesTab product={{ id: 'p1', ruleKind: 'FixedItem', phrase: 'Portão' }} lines={[line]} onProduct={vi.fn()} onLines={vi.fn()} kinds={undefined} insights={insights as never} serverErrors={{}} readOnly={false} />)
    expect(screen.getByText('Trilhos')).toBeTruthy()
    expect(screen.getByText(/Trilho T89 · 4 · sempre/)).toBeTruthy()
    expect(screen.getByText('Com erro')).toBeTruthy()
    expect(screen.getByText(/Este item aparece em 2 regras com perdas diferentes/)).toBeTruthy()
  })

  it('Duplicar cria uma cópia sem id logo abaixo', () => {
    const onLines = vi.fn()
    const line: LineDoc = { id: 'l1', item: { ruleKind: 'FixedItem', phrase: 'A' }, quantity: { ruleKind: 'Fixed', phrase: '1' } }
    wrap(<MaterialRulesTab product={{ id: 'p1', ruleKind: 'FixedItem' }} lines={[line]} onProduct={vi.fn()} onLines={onLines} kinds={undefined} insights={noInsights} serverErrors={{}} readOnly={false} />)
    fireEvent.click(screen.getByRole('button', { name: /Duplicar/ }))
    expect(onLines).toHaveBeenCalledWith([line, expect.objectContaining({ id: null })])
  })

  it('Verificações vazio oferece a primeira e mostra gravidade em chip', () => {
    const { rerender } = wrap(<ChecksTab checks={[]} onChange={vi.fn()} kinds={undefined} serverErrors={{}} readOnly={false} />)
    expect(screen.getByRole('button', { name: 'Nova verificação' })).toBeTruthy()
    const check: CheckDoc = { id: 'k1', severity: 'Warn', message: 'Largura alta', phrase: 'Largura entre 1 e 6', ruleKind: 'WithinRange' }
    rerender(<RuleProvider value={ctxValue}><ChecksTab checks={[check]} onChange={vi.fn()} kinds={undefined} serverErrors={{}} readOnly={false} /></RuleProvider>)
    expect(screen.getByText('Só avisa')).toBeTruthy()
    expect(screen.getByText('Largura alta')).toBeTruthy()
  })
})
