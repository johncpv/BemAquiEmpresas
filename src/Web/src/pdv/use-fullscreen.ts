import { useCallback, useEffect, useState } from 'react'

/** Este aparelho ficou em tela cheia da última vez (PDV-16 CA 4). Por aparelho, não por operador. */
export const PDV_FULLSCREEN_KEY = 'bq.pdv.telaCheia'

function remembered(): boolean {
  try {
    return localStorage.getItem(PDV_FULLSCREEN_KEY) === '1'
  } catch {
    return false
  }
}

function remember(on: boolean): void {
  try {
    if (on) localStorage.setItem(PDV_FULLSCREEN_KEY, '1')
    else localStorage.removeItem(PDV_FULLSCREEN_KEY)
  } catch {
    // sem armazenamento: a preferência só não fica lembrada
  }
}

type KeyboardLock = { lock?: (keys: string[]) => Promise<void>; unlock?: () => void }
const keyboardLock = (): KeyboardLock | undefined => (typeof navigator === 'undefined' ? undefined : (navigator as Navigator & { keyboard?: KeyboardLock }).keyboard)

async function enterFullscreen(): Promise<void> {
  await document.documentElement.requestFullscreen()
  // Em tela cheia o Esc do navegador sairia dela a cada folha fechada pelo teclado. Com a tecla presa, o Esc continua fechando as folhas do
  // caixa e a tela cheia só sai pelo botão ou segurando o Esc (o aviso do próprio navegador explica).
  await keyboardLock()?.lock?.(['Escape'])?.catch(() => undefined)
}

/**
 * Tela cheia do caixa pela Fullscreen API (PDV-16 CA 3 e 4): o botão liga e desliga; segurar o Esc também sai. A preferência fica no
 * aparelho. O navegador só entra em tela cheia depois de um gesto: se o aparelho estava em tela cheia, o primeiro toque ou tecla volta a ela.
 * Navegador sem a API (`supported` falso): o botão não aparece.
 */
export function usePdvFullscreen(): { supported: boolean; full: boolean; toggle: () => void } {
  const supported = typeof document !== 'undefined' && !!document.fullscreenEnabled
  const [full, setFull] = useState(() => typeof document !== 'undefined' && !!document.fullscreenElement)

  useEffect(() => {
    if (!supported) return
    // Recarregar ou fechar a janela também tira a tela cheia: aí a preferência continua valendo para a próxima abertura.
    let leaving = false
    const leave = () => { leaving = true }
    const change = () => {
      const on = !!document.fullscreenElement
      setFull(on)
      // Saiu pelo botão ou pelo Esc: o aparelho deixa de voltar sozinho à tela cheia.
      if (!on) {
        if (!leaving) remember(false)
        keyboardLock()?.unlock?.()
      }
    }
    document.addEventListener('fullscreenchange', change)
    window.addEventListener('pagehide', leave)
    return () => {
      document.removeEventListener('fullscreenchange', change)
      window.removeEventListener('pagehide', leave)
    }
  }, [supported])

  // Reabriu o caixa num aparelho que estava em tela cheia: o primeiro gesto volta a ela (uma vez).
  useEffect(() => {
    if (!supported || !remembered() || document.fullscreenElement) return
    const restore = (event: Event) => {
      if (event instanceof KeyboardEvent && event.key === 'Escape') return
      off()
      if (!document.fullscreenElement) void enterFullscreen().catch(() => undefined)
    }
    const off = () => {
      window.removeEventListener('pointerdown', restore, true)
      window.removeEventListener('keydown', restore, true)
    }
    window.addEventListener('pointerdown', restore, true)
    window.addEventListener('keydown', restore, true)
    return off
  }, [supported])

  const toggle = useCallback(() => {
    if (!supported) return
    if (document.fullscreenElement) {
      remember(false)
      void document.exitFullscreen().catch(() => undefined)
      return
    }

    remember(true)
    void enterFullscreen().catch(() => remember(false))
  }, [supported])

  return { supported, full, toggle }
}
