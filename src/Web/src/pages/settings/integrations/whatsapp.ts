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
