/**
 * Instalar o caixa como aplicativo, sob demanda (PDV-16 CA 5 e 6). O Chrome e o Edge oferecem a instalação sozinhos (ícone na barra, faixa no
 * Android); no caixa isso atrapalha o operador. Aqui o convite automático é segurado (`beforeinstallprompt` com `preventDefault`) e só aparece
 * quando alguém toca em "Instalar": no aviso de armazenamento ou em Ajustes do caixa. Instalado, o caixa abre por ícone, em janela própria, e o
 * navegador passa a garantir os dados guardados no aparelho.
 */
interface InstallPromptEvent extends Event {
  prompt: () => Promise<void>
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>
}

export type InstallOutcome = 'accepted' | 'dismissed' | 'unavailable'

let deferred: InstallPromptEvent | null = null
const listeners = new Set<() => void>()
const notify = () => { for (const l of listeners) l() }

/** Liga a escuta (uma vez, antes de o app montar: o navegador pode disparar o evento cedo). Devolve como desligar. */
export function initInstallPrompt(target: Pick<Window, 'addEventListener' | 'removeEventListener'> | undefined = typeof window === 'undefined' ? undefined : window): () => void {
  if (!target) return () => undefined
  const onPrompt = (event: Event) => {
    event.preventDefault()
    deferred = event as InstallPromptEvent
    notify()
  }
  const onInstalled = () => {
    deferred = null
    notify()
  }
  target.addEventListener('beforeinstallprompt', onPrompt)
  target.addEventListener('appinstalled', onInstalled)
  return () => {
    target.removeEventListener('beforeinstallprompt', onPrompt)
    target.removeEventListener('appinstalled', onInstalled)
    deferred = null
  }
}

/** O navegador ofereceu a instalação e ela ainda não foi feita. */
export function canInstall(): boolean {
  return deferred !== null
}

export function onInstallChange(listener: () => void): () => void {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

/** Abre a instalação do navegador. O convite só vale uma vez: depois da resposta, o navegador manda outro se ainda couber. */
export async function promptInstall(): Promise<InstallOutcome> {
  const event = deferred
  if (!event) return 'unavailable'
  deferred = null
  notify()
  try {
    await event.prompt()
    return (await event.userChoice).outcome
  } catch {
    return 'dismissed'
  }
}

/** "Agora não" no aviso de armazenamento: some até o dia seguinte (o risco continua, então o aviso volta). */
export const INSTALL_NOTICE_KEY = 'bq.pdv.avisoInstalar'

const dayOf = (now: Date) => `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`

export function installNoticeDismissed(now: Date = new Date(), storage: Pick<Storage, 'getItem'> | undefined = safeStorage()): boolean {
  try {
    return storage?.getItem(INSTALL_NOTICE_KEY) === dayOf(now)
  } catch {
    return false
  }
}

export function dismissInstallNotice(now: Date = new Date(), storage: Pick<Storage, 'setItem'> | undefined = safeStorage()): void {
  try {
    storage?.setItem(INSTALL_NOTICE_KEY, dayOf(now))
  } catch {
    // sem armazenamento: o aviso só volta ao recarregar
  }
}

function safeStorage(): Storage | undefined {
  try {
    return typeof localStorage === 'undefined' ? undefined : localStorage
  } catch {
    return undefined
  }
}
