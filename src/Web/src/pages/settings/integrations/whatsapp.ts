import type { StatusTone } from '@/components/ui/status-chip'

/** Texto do custo (ATD-06a CA 6), com o nome da empresa. */
export function costText(company: string): string {
  return `As mensagens são cobradas pela Meta na conta do WhatsApp que a ${company} usa no Conecta.`
}

/** Chip da situação do envio: pronto e ligado (ok), pronto e desligado (info), falta algo (warn). */
export function channelState(view: { enabled: boolean; ready: boolean; connection: string }): { tone: StatusTone; text: string } {
  if (view.ready && view.enabled) return { tone: 'ok', text: 'Enviando pelo Conecta' }
  if (view.ready) return { tone: 'info', text: 'Pronto, envio desligado' }
  if (view.connection === 'none') return { tone: 'info', text: 'Conecta não conectado' }
  return { tone: 'warn', text: view.connection === 'suspended' ? 'Conexão suspensa' : 'Falta autorizar o WhatsApp' }
}

const STATUS: Record<string, { text: string; tone: StatusTone }> = {
  Queued: { text: 'Aguardando', tone: 'info' },
  Held: { text: 'Limite do dia', tone: 'warn' },
  Pending: { text: 'Com o Conecta', tone: 'info' },
  Sent: { text: 'Enviada', tone: 'ok' },
  Delivered: { text: 'Entregue', tone: 'ok' },
  Read: { text: 'Lida', tone: 'ok' },
  Failed: { text: 'Falhou', tone: 'crit' },
  Cancelled: { text: 'Cancelada', tone: 'warn' },
}

/** Situação da mensagem em português, com o tom do chip. */
export function messageStatus(status: string): { text: string; tone: StatusTone } {
  return STATUS[status] ?? { text: status, tone: 'info' }
}

const TEMPLATES: Record<string, string> = { identity_code: 'Código de verificação' }

export function templateName(template: string): string {
  return TEMPLATES[template] ?? template
}

/** Resultado da marcação "Pediu para sair" ou "Pediu para voltar" (ATD-06a CA 11). */
export type OptOutResult = { optedOut: boolean; conecta: string }

/** O que dizer sobre o Conecta (revisão E1): conexão que não assina as marcas pede para autorizar de novo, sem dizer que não está conectado. */
export function optOutConectaText(conecta: string): string {
  if (conecta === 'linked') return ' O Conecta fica sabendo.'
  if (conecta === 'reauthorize') return ' Autorize de novo o Conecta para ele receber estas marcas.'
  return ' O Conecta não está conectado: a marca vale só no ERP.'
}

/**
 * Frase do resultado (revisão E6): a mesma para o telefone novo e para o que já estava marcado, para a tela não revelar quem já tinha pedido para sair.
 */
export function optOutResultText(result: OptOutResult): string {
  const conecta = optOutConectaText(result.conecta)
  return result.optedOut
    ? 'Marcado: esse telefone não recebe avisos pelo WhatsApp. Os que ainda não tinham saído foram cancelados.' + conecta
    : 'Marcado: pediu para voltar. Os avisos voltam quando ele aceitar de novo no portal.' + conecta
}
