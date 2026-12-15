import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { installPreloadErrorListener, isChunkLoadError, RELOAD_MARK, reloadOnce } from './chunk-reload'

beforeEach(() => sessionStorage.clear())
afterEach(() => vi.restoreAllMocks())

describe('recarga única por chunk antigo (PERF-01)', () => {
  it('reconhece o erro de import dinâmico', () => {
    expect(isChunkLoadError(new TypeError('Failed to fetch dynamically imported module: /assets/X-1.js'))).toBe(true)
    expect(isChunkLoadError(new Error('outro erro'))).toBe(false)
  })

  it('recarrega na primeira falha e não na segunda', () => {
    const reload = vi.fn()
    expect(reloadOnce(reload, () => 1000)).toBe(true)
    expect(reloadOnce(reload, () => 2000)).toBe(false)
    expect(reload).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem(RELOAD_MARK)).toBe('1000')
  })

  it('depois de 10 s a marca vale de novo', () => {
    const reload = vi.fn()
    reloadOnce(reload, () => 1000)
    expect(reloadOnce(reload, () => 12_000)).toBe(true)
    expect(reload).toHaveBeenCalledTimes(2)
  })

  it('o listener vite:preloadError cancela o erro e recarrega uma vez', () => {
    const reload = vi.fn()
    vi.stubGlobal('location', { ...window.location, reload })
    installPreloadErrorListener()
    const first = new Event('vite:preloadError', { cancelable: true })
    window.dispatchEvent(first)
    expect(first.defaultPrevented).toBe(true)
    const second = new Event('vite:preloadError', { cancelable: true })
    window.dispatchEvent(second)
    expect(second.defaultPrevented).toBe(false)
    expect(reload).toHaveBeenCalledTimes(1)
    vi.unstubAllGlobals()
  })
})
