import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { SANDBOX_BANNER_TEXT } from '@/lib/sandbox'
import { SandboxSimulatedCard } from './sandbox-simulated'

describe('empresa de teste: banco e emissor simulados (INT-12b CA 14)', () => {
  it('o cartão do banco diz que é simulado e como forçar erro', () => {
    render(<SandboxSimulatedCard service="bank" />)
    expect(screen.getByRole('heading', { name: /Banco simulado/ })).toBeTruthy()
    expect(screen.getByText(/,91/)).toBeTruthy()
    expect(screen.getByText(/,92/)).toBeTruthy()
    expect(screen.queryByRole('textbox')).toBeNull()
  })

  it('o cartão do emissor diz que é simulado e como forçar erro', () => {
    render(<SandboxSimulatedCard service="fiscal" />)
    expect(screen.getByRole('heading', { name: /Emissor simulado/ })).toBeTruthy()
    expect(screen.getByText(/,81/)).toBeTruthy()
    expect(screen.getByText(/,82/)).toBeTruthy()
  })

  it('a faixa avisa que boleto, nota e e-mail são simulados', () => {
    expect(SANDBOX_BANNER_TEXT).toBe('Ambiente de teste — nada aqui é real. Boleto, nota e e-mail são simulados.')
  })
})
