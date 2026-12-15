import { render, screen } from '@testing-library/react'
import { Component, Suspense, type ReactNode } from 'react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { lazyPage } from './chunk-reload'

class Boundary extends Component<{ children: ReactNode }, { error?: Error }> {
  state: { error?: Error } = {}
  static getDerivedStateFromError(error: Error) { return { error } }
  render() { return this.state.error ? <p>erro: {this.state.error.message}</p> : this.props.children }
}

const failure = () => Promise.reject(new TypeError('Failed to fetch dynamically imported module: /assets/Old-1.js'))

beforeEach(() => sessionStorage.clear())

describe('lazyPage (PERF-01)', () => {
  it('na primeira falha recarrega a página; na segunda, o erro sobe', async () => {
    const reload = vi.fn()
    vi.stubGlobal('location', { ...window.location, reload })
    const First = lazyPage(failure)
    const { unmount } = render(<Boundary><Suspense fallback="carregando"><First /></Suspense></Boundary>)
    await vi.waitFor(() => expect(reload).toHaveBeenCalledTimes(1))
    expect(screen.queryByText(/erro:/)).toBeNull()
    unmount()

    const Second = lazyPage(failure)
    render(<Boundary><Suspense fallback="carregando"><Second /></Suspense></Boundary>)
    expect(await screen.findByText(/erro: Failed to fetch dynamically/)).toBeTruthy()
    expect(reload).toHaveBeenCalledTimes(1)
    vi.unstubAllGlobals()
  })

  it('carrega a tela quando o import funciona', async () => {
    const Page = lazyPage(() => Promise.resolve({ default: () => <p>tela pronta</p> }))
    render(<Suspense fallback="carregando"><Page /></Suspense>)
    expect(await screen.findByText('tela pronta')).toBeTruthy()
  })
})
