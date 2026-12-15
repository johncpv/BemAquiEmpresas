import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { RouteError } from './RouteError'

describe('RouteError (PERF-01)', () => {
  it('chunk que sumiu: mensagem de atualização e botão Recarregar', () => {
    render(<RouteError error={new TypeError('Failed to fetch dynamically imported module: /assets/A-1.js')} />)
    expect(screen.getByText('O sistema foi atualizado.')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Recarregar' })).toBeTruthy()
  })

  it('outro erro: estado de erro padrão', () => {
    render(<RouteError error={new Error('x')} reset={() => {}} />)
    expect(screen.getByRole('button', { name: 'Tentar de novo' })).toBeTruthy()
  })
})
