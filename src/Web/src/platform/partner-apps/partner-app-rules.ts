import type { StatusTone } from '@/components/ui/status-chip'

/** Situação do aplicativo parceiro (INT-11 CA 2): função única para a lista e o detalhe. */
export const PARTNER_APP_STATUS: Record<string, { label: string; tone: StatusTone }> = {
  Draft: { label: 'Rascunho', tone: 'neutral' },
  Testing: { label: 'Em teste', tone: 'info' },
  Certifying: { label: 'Em homologação', tone: 'warn' },
  Homologated: { label: 'Homologado', tone: 'ok' },
  Suspended: { label: 'Suspenso', tone: 'crit' },
}

export function partnerAppStatus(status: string): { label: string; tone: StatusTone } {
  return PARTNER_APP_STATUS[status] ?? { label: status, tone: 'neutral' }
}

/** Mudança de situação (CA 10): o botão, o título e a confirmação; se pede 2FA e motivo. A regra que vale é a do servidor. */
export interface Move {
  to: string
  verb: string
  done: string
  title: (name: string) => string
  totp: boolean
  reason: 'none' | 'reason' | 'note'
}

export const MOVES: Record<string, Move[]> = {
  Draft: [{ to: 'Testing', verb: 'Liberar para teste', done: 'Liberado para teste', title: (n) => `Liberar o ${n} para teste?`, totp: false, reason: 'none' }],
  Testing: [
    { to: 'Certifying', verb: 'Enviar para homologação', done: 'Enviado para homologação', title: (n) => `Enviar o ${n} para homologação?`, totp: false, reason: 'none' },
    { to: 'Draft', verb: 'Voltar para rascunho', done: 'Voltou para rascunho', title: (n) => `Voltar o ${n} para rascunho?`, totp: true, reason: 'reason' },
  ],
  Certifying: [
    { to: 'Homologated', verb: 'Promover a Homologado', done: 'Promovido a Homologado', title: (n) => `Promover o ${n} a Homologado?`, totp: true, reason: 'note' },
    { to: 'Testing', verb: 'Voltar para teste', done: 'Voltou para teste', title: (n) => `Voltar o ${n} para teste?`, totp: false, reason: 'reason' },
    { to: 'Draft', verb: 'Voltar para rascunho', done: 'Voltou para rascunho', title: (n) => `Voltar o ${n} para rascunho?`, totp: true, reason: 'reason' },
  ],
  Homologated: [{ to: 'Suspended', verb: 'Suspender', done: 'Suspenso', title: (n) => `Suspender o ${n}?`, totp: true, reason: 'reason' }],
  Suspended: [{ to: 'Homologated', verb: 'Reativar', done: 'Reativado', title: (n) => `Reativar o ${n}?`, totp: true, reason: 'reason' }],
}

/** O que falta para o próximo passo (CA 10, propositivo): null quando nada falta. */
export function blockedReason(app: { status: string; hasLiveTestSecret: boolean; problems: Record<string, string> }): string | null {
  if (app.status === 'Draft' && Object.keys(app.problems).length > 0) return 'Falta completar o cadastro.'
  if (app.status === 'Testing' && !app.hasLiveTestSecret) return 'Falta gerar a credencial de teste.'
  return null
}

/** Sugestão de identificador a partir do nome (CA 5): minúsculas, sem acento, com hífen, até 40 caracteres. */
export function suggestClientId(name: string): string {
  return name
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 40)
    .replace(/-+$/g, '')
}

/** Mesmo formato do servidor (PartnerAppRules). */
export const CLIENT_ID_PATTERN = /^[a-z0-9][a-z0-9._-]{2,39}$/

/** Situação do segredo (CA 13). */
export function secretState(row: { state: string; expiresAt?: string | null }, format: (iso: string) => string): { label: string; tone: StatusTone } {
  switch (row.state) {
    case 'Active':
      return { label: 'Ativo', tone: 'ok' }
    case 'Overlap':
      return { label: `Vale até ${row.expiresAt ? format(row.expiresAt) : ''}`.trim(), tone: 'warn' }
    case 'Revoked':
      return { label: 'Revogado', tone: 'neutral' }
    default:
      return { label: 'Vencido', tone: 'neutral' }
  }
}

/** Ambientes da aba Credenciais, na ordem da tela; <c>scope</c> é onde a credencial vale (INT-12a CA 26, ADR 0058 §18). */
export const ENVIRONMENTS = [
  { key: 'test', server: 'Test', label: 'teste', scope: 'Vale só em empresa de teste.' },
  { key: 'production', server: 'Production', label: 'produção', scope: 'Vale só em empresa real.' },
] as const

/** Gerar no ambiente (CA 12): teste em Em teste, Em homologação e Homologado; produção só em Homologado. */
export function canGenerate(status: string, environment: 'test' | 'production'): boolean {
  return environment === 'production' ? status === 'Homologated' : ['Testing', 'Certifying', 'Homologated'].includes(status)
}

/** Trocar (CA 13): Em teste, Em homologação, Homologado e Suspenso. */
export function canRotate(status: string): boolean {
  return ['Testing', 'Certifying', 'Homologated', 'Suspended'].includes(status)
}

/** Assunto do e-mail para o contato técnico (CA 22): sem motivo e sem segredo. */
export function contactMailto(email: string, name: string): string {
  return `mailto:${encodeURIComponent(email)}?subject=${encodeURIComponent(`BemAqui: ${name}`)}`
}

/** Liberar para empresa (INT-12a CA 25): Em teste e Em homologação só para empresa de teste; Homologado para qualquer uma. */
export function canReleaseTo(status: string, sandboxTenant: boolean): boolean {
  return status === 'Homologated' || (sandboxTenant && (status === 'Testing' || status === 'Certifying'))
}

/** Situação do item do checklist de homologação (INT-17 CA 1): Cumprido, Pendente, Manual (falta a marca) ou Não se aplica. */
export const CHECKLIST_STATE: Record<string, { label: string; tone: StatusTone }> = {
  Fulfilled: { label: 'Cumprido', tone: 'ok' },
  Pending: { label: 'Pendente', tone: 'warn' },
  Manual: { label: 'Manual', tone: 'info' },
  NotApplicable: { label: 'Não se aplica', tone: 'neutral' },
}

export function checklistState(state: string): { label: string; tone: StatusTone } {
  return CHECKLIST_STATE[state] ?? { label: state, tone: 'neutral' }
}

/** Resumo do checklist: quantos itens contam (fora os que não se aplicam) e quantos estão cumpridos. */
export function checklistProgress(items: { state: string }[]): { done: number; total: number } {
  const counted = items.filter((i) => i.state !== 'NotApplicable')
  return { done: counted.filter((i) => i.state === 'Fulfilled').length, total: counted.length }
}
