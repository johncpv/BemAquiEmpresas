import { describe, expect, it, vi } from 'vitest'
import { canInstall, dismissInstallNotice, initInstallPrompt, INSTALL_NOTICE_KEY, installNoticeDismissed, onInstallChange, promptInstall } from './install-prompt'

/** PDV-16 CA 5 e 6: o convite do navegador é segurado e só abre sob demanda; "Agora não" vale até o dia seguinte. */
function installEvent(outcome: 'accepted' | 'dismissed') {
  const event = new Event('beforeinstallprompt', { cancelable: true }) as Event & { prompt: () => Promise<void>; userChoice: Promise<{ outcome: string }> }
  event.prompt = vi.fn(() => Promise.resolve())
  event.userChoice = Promise.resolve({ outcome })
  return event
}

describe('instalar o caixa sob demanda (PDV-16)', () => {
  it('segura o convite automático e só abre a instalação quando pedem', async () => {
    const target = new EventTarget() as unknown as Window
    const off = initInstallPrompt(target)
    const changed = vi.fn()
    const unsubscribe = onInstallChange(changed)
    expect(canInstall()).toBe(false)
    expect(await promptInstall()).toBe('unavailable')

    const event = installEvent('accepted')
    target.dispatchEvent(event)
    expect(event.defaultPrevented).toBe(true)
    expect(event.prompt).not.toHaveBeenCalled()
    expect(canInstall()).toBe(true)
    expect(changed).toHaveBeenCalledTimes(1)

    expect(await promptInstall()).toBe('accepted')
    expect(event.prompt).toHaveBeenCalledTimes(1)
    // O convite vale uma vez só.
    expect(canInstall()).toBe(false)

    target.dispatchEvent(installEvent('dismissed'))
    expect(await promptInstall()).toBe('dismissed')

    target.dispatchEvent(installEvent('accepted'))
    target.dispatchEvent(new Event('appinstalled'))
    expect(canInstall()).toBe(false)
    unsubscribe()
    off()
  })

  it('"Agora não" esconde o aviso no dia e ele volta no dia seguinte', () => {
    const values = new Map<string, string>()
    const storage = { getItem: (k: string) => values.get(k) ?? null, setItem: (k: string, v: string) => { values.set(k, v) } }
    const today = new Date(2026, 11, 20, 9, 0)
    expect(installNoticeDismissed(today, storage)).toBe(false)

    dismissInstallNotice(today, storage)
    expect(values.get(INSTALL_NOTICE_KEY)).toBe('2026-12-20')
    expect(installNoticeDismissed(new Date(2026, 11, 20, 22, 0), storage)).toBe(true)
    expect(installNoticeDismissed(new Date(2026, 11, 21, 7, 0), storage)).toBe(false)
  })

  it('armazenamento bloqueado não derruba o caixa', () => {
    const broken = { getItem: () => { throw new Error('bloqueado') }, setItem: () => { throw new Error('bloqueado') } }
    expect(installNoticeDismissed(new Date(), broken)).toBe(false)
    expect(() => dismissInstallNotice(new Date(), broken)).not.toThrow()
  })
})
