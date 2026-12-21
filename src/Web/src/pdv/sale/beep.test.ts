import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

/** PDV-16 CA 1 e 2: bip de item lançado diferente do som de erro, e nenhum som com o som do caixa desligado. */
type Played = { frequency: number; start: number; stop: number }

function fakeAudio() {
  const played: Played[] = []
  class FakeAudioContext {
    state = 'running'
    currentTime = 10
    destination = {}
    createOscillator() {
      const tone: Played = { frequency: 0, start: 0, stop: 0 }
      played.push(tone)
      return {
        type: 'square',
        frequency: { set value(v: number) { tone.frequency = v } },
        connect: (node: unknown) => node,
        start: (at: number) => { tone.start = at },
        stop: (at: number) => { tone.stop = at },
      }
    }
    createGain() {
      return { gain: { value: 0 }, connect: (node: unknown) => node }
    }
    resume() {
      return Promise.resolve()
    }
  }
  vi.stubGlobal('AudioContext', FakeAudioContext)
  return played
}

describe('sons do caixa (PDV-16)', () => {
  beforeEach(() => { vi.resetModules() })
  afterEach(() => { vi.unstubAllGlobals() })

  it('item lançado toca um bip curto e agudo; erro toca dois toques graves', async () => {
    const played = fakeAudio()
    const { beepError, beepOk } = await import('./beep')

    beepOk()
    expect(played).toHaveLength(1)
    expect(played[0].frequency).toBeGreaterThan(1000)
    expect(played[0].stop - played[0].start).toBeLessThan(0.1)

    beepError()
    const error = played.slice(1)
    expect(error).toHaveLength(2)
    expect(error.every((t) => t.frequency < 500)).toBe(true)
    expect(error[1].start).toBeGreaterThan(error[0].stop)
  })

  it('com o som desligado neste aparelho, nada toca; religado, volta', async () => {
    const played = fakeAudio()
    const { beepError, beepOk, setSoundEnabled } = await import('./beep')

    setSoundEnabled(false)
    beepOk()
    beepError()
    expect(played).toHaveLength(0)

    setSoundEnabled(true)
    beepOk()
    expect(played).toHaveLength(1)
  })

  it('aparelho sem áudio segue em silêncio, sem erro', async () => {
    vi.stubGlobal('AudioContext', undefined)
    const { beepError, beepOk } = await import('./beep')
    expect(() => { beepOk(); beepError() }).not.toThrow()
  })
})
