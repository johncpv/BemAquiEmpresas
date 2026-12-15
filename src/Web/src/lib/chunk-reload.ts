import { lazy, type ComponentType } from 'react'

// PERF-01: com uma tela por chunk, quem está com a aba aberta durante um deploy pede um chunk de hash antigo (404). Recarrega uma única
// vez para pegar o index.html novo; a marca com carimbo de tempo evita laço se o chunk faltar de verdade e é limpa após 10 s sem erro.
export const RELOAD_MARK = 'bq:chunk-reload'
export const CLEAR_AFTER_MS = 10_000

export function isChunkLoadError(error: unknown): boolean {
  const text = error instanceof Error ? `${error.name} ${error.message}` : String(error)
  return /Failed to fetch dynamically imported module|error loading dynamically imported module|Importing a module script failed|ChunkLoadError|Loading chunk .* failed/i.test(text)
}

/** Recarrega a página se ainda não recarregou por esse motivo; devolve false quando já recarregou (o erro deve subir). */
export function reloadOnce(reload: () => void = () => location.reload(), now: () => number = Date.now): boolean {
  try {
    const mark = Number(sessionStorage.getItem(RELOAD_MARK))
    if (mark && now() - mark < CLEAR_AFTER_MS) return false
    sessionStorage.setItem(RELOAD_MARK, String(now()))
  } catch {
    return false
  }
  reload()
  return true
}

/** Limpa a marca depois de 10 s sem erro de chunk, para um próximo deploy poder recarregar de novo. */
export function scheduleMarkClear(): void {
  setTimeout(() => {
    try { sessionStorage.removeItem(RELOAD_MARK) } catch { /* sem sessionStorage */ }
  }, CLEAR_AFTER_MS)
}

export function installPreloadErrorListener(): void {
  window.addEventListener('vite:preloadError', (event) => {
    if (reloadOnce()) event.preventDefault()
  })
  scheduleMarkClear()
}

/** `lazy` de tela: falha de import dinâmico recarrega uma vez; na segunda, o erro sobe para o estado de erro da tela. */
export function lazyPage<T extends ComponentType<any>>(factory: () => Promise<{ default: T }>) {
  return lazy(async () => {
    try {
      return await factory()
    } catch (error) {
      if (isChunkLoadError(error) && reloadOnce()) return new Promise<{ default: T }>(() => {})
      throw error
    }
  })
}
