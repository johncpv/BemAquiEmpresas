/** Faixa do ambiente de demonstração (DEMO-02 CA 12, texto de tela da story): fixa, não fecha, com o papel. */
export const DEMO_BANNER_TITLE = 'Ambiente de demonstração'

/** Linha do papel na faixa: a vitrine volta ao estado inicial toda madrugada; o laboratório guarda os dados. */
export function demoRoleText(role: string | null | undefined): string | null {
  if (role === 'showcase') return 'Vitrine: volta ao estado inicial às 3h'
  if (role === 'lab') return 'Laboratório: os dados ficam guardados'
  return null
}

/** Prefixo do título da aba num tenant de demonstração. */
export const DEMO_TITLE_PREFIX = '[DEMO] '

/** Motivo gravado pelo servidor no e-mail barrado em demonstração (DemoErrors.EmailSkippedReason). */
export const DEMO_EMAIL_REASON = 'Ambiente de demonstração: e-mail não enviado.'
