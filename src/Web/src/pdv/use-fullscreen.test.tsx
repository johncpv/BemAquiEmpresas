import { act, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PDV_FULLSCREEN_KEY, usePdvFullscreen } from './use-fullscreen'

/** PDV-16 CA 3 e 4: o botão liga e desliga a tela cheia, a preferência fica no aparelho e o primeiro gesto volta a ela ao reabrir. */
function Probe() {
  const { supported, full, toggle } = usePdvFullscreen()
  return supported ? <button type="button" onClick={toggle}>{full ? 'Sair da tela cheia' : 'Tela cheia'}</button> : <p>sem tela cheia</p>
}

const root = document.documentElement as unknown as { requestFullscreen?: () => Promise<void> }
const doc = document as unknown as { exitFullscreen?: () => Promise<void> }
let element: Element | null = null
let request: ReturnType<typeof vi.fn>
let exit: ReturnType<typeof vi.fn>

const change = (next: Element | null) => act(() => { element = next; document.dispatchEvent(new Event('fullscreenchange')) })

beforeEach(() => {
  element = null
  localStorage.clear()
  Object.defineProperty(document, 'fullscreenElement', { configurable: true, get: () => element })
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, get: () => true })
  request = vi.fn(() => Promise.resolve())
  exit = vi.fn(() => Promise.resolve())
  root.requestFullscreen = request as unknown as () => Promise<void>
  doc.exitFullscreen = exit as unknown as () => Promise<void>
})

afterEach(() => {
  delete root.requestFullscreen
  delete doc.exitFullscreen
  delete (document as { fullscreenElement?: unknown }).fullscreenElement
  delete (document as { fullscreenEnabled?: unknown }).fullscreenEnabled
})

describe('tela cheia do caixa (PDV-16)', () => {
  it('o botão entra e sai, e a preferência fica guardada no aparelho', () => {
    render(<Probe />)
    fireEvent.click(screen.getByRole('button', { name: 'Tela cheia' }))
    expect(request).toHaveBeenCalledTimes(1)
    expect(localStorage.getItem(PDV_FULLSCREEN_KEY)).toBe('1')

    change(document.documentElement)
    fireEvent.click(screen.getByRole('button', { name: 'Sair da tela cheia' }))
    expect(exit).toHaveBeenCalledTimes(1)
    change(null)
    expect(screen.getByRole('button', { name: 'Tela cheia' })).toBeTruthy()
    expect(localStorage.getItem(PDV_FULLSCREEN_KEY)).toBeNull()
  })

  it('sair pelo Esc do navegador esquece a preferência; recarregar a página não', () => {
    localStorage.setItem(PDV_FULLSCREEN_KEY, '1')
    element = document.documentElement
    const first = render(<Probe />)
    act(() => { window.dispatchEvent(new Event('pagehide')) })
    change(null)
    expect(localStorage.getItem(PDV_FULLSCREEN_KEY)).toBe('1')
    first.unmount()

    element = document.documentElement
    render(<Probe />)
    change(null)
    expect(localStorage.getItem(PDV_FULLSCREEN_KEY)).toBeNull()
  })

  it('aparelho que estava em tela cheia volta a ela no primeiro gesto, uma vez só', () => {
    localStorage.setItem(PDV_FULLSCREEN_KEY, '1')
    render(<Probe />)
    expect(request).not.toHaveBeenCalled()

    fireEvent.keyDown(window, { key: 'Escape' })
    expect(request).not.toHaveBeenCalled()
    fireEvent.keyDown(window, { key: '7' })
    expect(request).toHaveBeenCalledTimes(1)
    fireEvent.keyDown(window, { key: '8' })
    expect(request).toHaveBeenCalledTimes(1)
  })

  it('navegador sem a API não mostra o botão', () => {
    Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, get: () => false })
    render(<Probe />)
    expect(screen.getByText('sem tela cheia')).toBeTruthy()
  })
})
