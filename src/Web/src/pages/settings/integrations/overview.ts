import type { HelpDocument, IntegrationCard, IntegrationStepState } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'

/** Seção da ajuda de cada integração com o texto dos passos (ITG-02 CA 4); o catálogo do backend tem um passo por item, na ordem. */
export const STEPS_SECTION = 'Passos na Central'

/** CA 5: vazio da Central, com o que existe (decisão 1 do PO: só as integrações que existem). */
export const EMPTY_TITLE = 'Nenhuma integração disponível no seu plano'
export const EMPTY_DESCRIPTION =
  'O BemAqui se integra com o Banco Inter (boleto com Pix e extrato), o Emissor fiscal (NF-e e NFS-e com o certificado A1), o Conecta e o WhatsApp, aplicativos parceiros e canais de venda. Fale com o suporte do BemAqui para incluir no plano.'

const TONE: Record<string, StatusTone> = { Critical: 'crit', Warning: 'warn', Info: 'info', Ok: 'ok', NotStarted: 'neutral' }

/** Tom do StatusChip pelo tom do backend (cor semântica separada do acento; nenhuma cor literal). */
export const chipTone = (tone: string): StatusTone => TONE[tone] ?? 'neutral'

/** Faixa lateral do cartão (como o cartão atrasado): vermelha no crítico, âmbar no alerta e na fonte que falhou. */
export function stripeClass(card: Pick<IntegrationCard, 'state' | 'tone'>): string {
  if (card.state === 'Locked') return ''
  if (card.state === 'Failed') return 'border-l-4 border-l-warn'
  if (card.tone === 'Critical') return 'border-l-4 border-l-crit'
  if (card.tone === 'Warning') return 'border-l-4 border-l-warn'
  return ''
}

/** Itens da seção "Passos na Central" da ajuda (lista com "- "), já com os termos do perfil resolvidos pelo backend. */
export function stepTexts(doc: Pick<HelpDocument, 'sections'> | undefined): string[] {
  const body = doc?.sections.find((s) => s.title === STEPS_SECTION)?.body ?? ''
  return body
    .split('\n')
    .map((l) => /^[-*] (.*)$/.exec(l.trim())?.[1])
    .filter((t): t is string => !!t)
}

export type StepMark = 'done' | 'pending' | 'outside' | 'na'

/** Situação do passo: feito, a fazer, de fora (anotação na ITG-03) ou não se aplica (empresa de teste). */
export function stepMark(step: IntegrationStepState): StepMark {
  if (step.origin === 'Outside') return 'outside'
  if (step.done === true) return 'done'
  if (step.done === false) return 'pending'
  return 'na'
}

export const STEP_MARK_LABEL: Record<StepMark, string> = { done: 'Feito', pending: 'A fazer', outside: 'Fora do sistema', na: 'Não se aplica' }

/** Passos com o texto da ajuda; sem a ajuda carregada, o código do passo fica no lugar (nunca some o passo). */
export function stepsWithText(steps: readonly IntegrationStepState[], doc: Pick<HelpDocument, 'sections'> | undefined) {
  const texts = stepTexts(doc)
  return steps.map((s, i) => ({ ...s, text: texts[i] ?? s.code, mark: stepMark(s) }))
}
