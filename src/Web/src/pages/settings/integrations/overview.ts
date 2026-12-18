import type { HelpDocument, IntegrationCard, IntegrationStepState, IntegrationStepWait } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'
import { formatDate } from '@/lib/format'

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

/** Corpo de uma seção da ajuda pelo título. */
export function sectionBody(doc: Pick<HelpDocument, 'sections'> | undefined, title: string): string {
  return doc?.sections.find((s) => s.title === title)?.body ?? ''
}

/** Texto sem a marcação de Markdown (negrito e código), para mostrar como texto simples. */
export const plain = (text: string) => text.replace(/\*\*/g, '').replace(/`/g, '')

/** Itens de lista ("- ") de uma seção da ajuda, já com os termos do perfil resolvidos pelo backend. */
export function sectionItems(doc: Pick<HelpDocument, 'sections'> | undefined, title: string): string[] {
  return sectionBody(doc, title)
    .split('\n')
    .map((l) => /^[-*] (.*)$/.exec(l.trim())?.[1])
    .filter((t): t is string => !!t)
}

/** Itens da seção "Passos na Central" da ajuda (um por passo, na ordem do catálogo). */
export const stepTexts = (doc: Pick<HelpDocument, 'sections'> | undefined): string[] => sectionItems(doc, STEPS_SECTION)

/** Seções da ajuda do Inter usadas no checklist guiado (ITG-03, decisão 4 do PO: o texto vem da ajuda, sem tabela). */
export const INTER_SECTIONS = { mark: 'Marque no Inter', dontMark: 'Não marque no Inter', bank: 'Internet Banking do Inter', chase: 'Texto para cobrar o Inter' } as const

/** Primeiro link https da seção (o do Internet Banking). */
export function firstLink(body: string): { label: string; href: string } | null {
  const m = /\[([^\]]+)\]\((https:\/\/[^)\s]+)\)/.exec(body)
  return m ? { label: m[1], href: m[2] } : null
}

/** Texto pronto para cobrar o banco, com a data do pedido no lugar de "__/__/____" (o resto o cliente completa). */
export function chaseText(template: string, requestedOn: string | null | undefined): string {
  const text = plain(template.trim())
  return requestedOn ? text.replace('__/__/____', formatDate(requestedOn)) : text
}

/** "Pedido ao Inter há N dias úteis; o Inter informa até 30." (CA 3). */
export function waitText(wait: IntegrationStepWait): string {
  const days = wait.businessDays === 1 ? '1 dia útil' : `${wait.businessDays} dias úteis`
  return wait.overdue
    ? `Pedido ao Inter há ${days}, e o Inter informa até ${wait.limit}. Passou do prazo: cobre o gerente.`
    : `Pedido ao Inter há ${days}; o Inter informa até ${wait.limit}.`
}

/** Como a anotação se lê depois de feita ("Pedi ao Inter em 02/12/2026"). */
export const DONE_PREFIX: Record<string, string> = {
  bank_request: 'Pedi ao Inter em',
  bank_approval: 'Aprovada em',
  bank_files: 'Baixei em',
  // ITG-04: passos de fora do fiscal (sem prazo de espera).
  certificate_a1: 'Comprei o A1 em',
  accountant: 'Recebi as respostas da contadora em',
  city_hall: 'Recebi os dados da prefeitura em',
  cnae: 'Conferi o CNAE em',
}

/** Integrações com checklist anotável (ITG-03 no Inter, ITG-04 no fiscal): cada uma tem o próprio par de rotas de anotar e desfazer. */
export type ChecklistKey = 'inter' | 'fiscal'

export const isChecklistKey = (key: string): key is ChecklistKey => key === 'inter' || key === 'fiscal'

/** Cartões com "Baixar roteiro" em PDF (ITG-06): Inter (um por conta), fiscal, Conecta e WhatsApp. */
export const ROADMAP_KEYS = ['inter', 'fiscal', 'conecta', 'whatsapp'] as const

export const hasRoadmap = (key: string) => (ROADMAP_KEYS as readonly string[]).includes(key)

/** "Falta 1 campo a conferir" ou "Faltam N campos a conferir" (ITG-04 CA 2). */
export const pendingFieldsText = (count: number) => (count === 1 ? 'Falta 1 campo a conferir' : `Faltam ${count} campos a conferir`)

/** Hoje em America/Sao_Paulo (yyyy-mm-dd), o padrão e o máximo do seletor de data. */
export function businessToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
}

/** Passo de fora que a integração deixa anotar (ITG-03): tem valor (feito ou a anotar). */
export const annotatable = (step: IntegrationStepState) => step.origin === 'Outside' && (step.done === true || step.done === false)

export type StepMark = 'done' | 'pending' | 'outside' | 'na'

/** Situação do passo: feito, a fazer, de fora sem anotação nesta integração ou não se aplica (empresa de teste). */
export function stepMark(step: IntegrationStepState): StepMark {
  if (step.done === true) return 'done'
  if (step.done === false) return 'pending'
  if (step.origin === 'Outside') return 'outside'
  return 'na'
}

export const STEP_MARK_LABEL: Record<StepMark, string> = { done: 'Feito', pending: 'A fazer', outside: 'Fora do sistema', na: 'Não se aplica' }

/** Passos com o texto da ajuda; sem a ajuda carregada, o código do passo fica no lugar (nunca some o passo). */
export function stepsWithText(steps: readonly IntegrationStepState[], doc: Pick<HelpDocument, 'sections'> | undefined) {
  const texts = stepTexts(doc)
  return steps.map((s, i) => ({ ...s, text: plain(texts[i] ?? s.code), mark: stepMark(s) }))
}
