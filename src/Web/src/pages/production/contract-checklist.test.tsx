import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { ContractDiffers, ContractHeading } from './contract-checklist'
import { CONTRACT_DIFFERS, CONTRACT_SECTION, contractMemorial, splitContract } from './contract-checklist-rules'

afterEach(cleanup)

describe('Conforme contrato (CFG-04c)', () => {
  const items = [
    { id: 'a', text: 'Cabine limpa', fromContract: false },
    { id: 'b', text: 'Largura do vão: 2,40 m', fromContract: true, contractMemorial: 'MEM-2026-0001 (revisão 1)' },
    { id: 'c', text: 'Cor: Branco', fromContract: true, contractMemorial: 'MEM-2026-0001 (revisão 1)', differsFromContract: true },
  ]

  it('separa os itens do roteiro dos do contrato e acha o memorial de origem', () => {
    const { own, contract } = splitContract(items)
    expect(own.map((i) => i.id)).toEqual(['a'])
    expect(contract.map((i) => i.id)).toEqual(['b', 'c'])
    expect(contractMemorial(items)).toBe('MEM-2026-0001 (revisão 1)')
    expect(contractMemorial([{}])).toBeNull()
  })

  it('o título tem o texto e o número do memorial, não só cor', () => {
    render(<ContractHeading memorial="MEM-2026-0001 (revisão 1)" />)
    expect(screen.getByRole('heading', { name: new RegExp(CONTRACT_SECTION) })).toBeTruthy()
    expect(screen.getByText(/Memorial MEM-2026-0001 \(revisão 1\)/)).toBeTruthy()
  })

  it('a marca de diferença é texto', () => {
    render(<ContractDiffers />)
    expect(screen.getByRole('note').textContent).toBe(CONTRACT_DIFFERS)
  })

  it('texto com marcação aparece literal (escapado)', () => {
    const { container } = render(<ul><li>{'<script>alert(1)</script>: 2 m'}</li></ul>)
    expect(container.querySelector('script')).toBeNull()
    expect(container.textContent).toContain('<script>')
  })
})
