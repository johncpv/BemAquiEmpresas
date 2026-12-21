/**
 * Sons do caixa (PDV-02 CA 3 e PDV-16 CA 1 e 2): um bip curto e agudo a cada item lançado, para o operador saber sem olhar a tela, e um som
 * grave e duplo no erro (produto não encontrado, sem preço, sem estoque). Os dois são diferentes de propósito: quem bipa de costas para a tela
 * distingue pelo ouvido. Sem áudio no aparelho, ou com o som desligado em Ajustes do caixa, segue em silêncio: a mensagem na tela basta.
 */
type Tone = { frequency: number; durationMs: number; delayMs?: number; type?: OscillatorType }

/** Item lançado: um toque curto e agudo. */
export const OK_TONES: readonly Tone[] = [{ frequency: 1568, durationMs: 70, type: 'sine' }]
/** Erro: dois toques graves. */
export const ERROR_TONES: readonly Tone[] = [{ frequency: 330, durationMs: 140 }, { frequency: 330, durationMs: 140, delayMs: 200 }]

let context: AudioContext | null = null
let enabled = true

/** Liga ou desliga o som deste aparelho (a escolha fica nos ajustes do caixa, no `LocalStore`). */
export function setSoundEnabled(on: boolean): void {
  enabled = on
}

function play(tones: readonly Tone[]): void {
  if (!enabled) return
  try {
    context ??= new AudioContext()
    // O navegador suspende o áudio até o primeiro gesto; bipar ou digitar já é um gesto.
    if (context.state === 'suspended') void context.resume().catch(() => undefined)
    const now = context.currentTime
    for (const tone of tones) {
      const oscillator = context.createOscillator()
      const gain = context.createGain()
      oscillator.type = tone.type ?? 'square'
      oscillator.frequency.value = tone.frequency
      gain.gain.value = 0.15
      oscillator.connect(gain).connect(context.destination)
      const start = now + (tone.delayMs ?? 0) / 1000
      oscillator.start(start)
      oscillator.stop(start + tone.durationMs / 1000)
    }
  } catch {
    // sem Web Audio: só a mensagem
  }
}

/** Item registrado na venda. */
export function beepOk(): void {
  play(OK_TONES)
}

/** Algo não deu certo: o item não entrou. */
export function beepError(): void {
  play(ERROR_TONES)
}
