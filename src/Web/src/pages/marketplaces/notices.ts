import type { StatusTone } from '@/components/ui/status-chip'

/** Textos e regras da aba Avisos da conta (MKT-00c2 CA 20 e 21). Na tela diz-se "aviso do canal", nunca "webhook", "tópico" nem "payload". */

export const NOTICES_PAGE_SIZE = 20

export const NOTICES_EMPTY = 'Nenhum aviso recebido ainda. Os avisos chegam quando algo muda na sua conta do canal.'
export const NOTICES_ERROR = 'Não foi possível carregar os avisos'
export const NOTICES_ERROR_HINT = 'Tente de novo; se continuar, veja a Saúde da integração.'
export const NOTICES_INTRO = 'Os avisos que o canal mandou para esta conta. O aviso só diz o que mudou; o sistema confere com o canal antes de usar.'
export const NOTICE_DICA = 'Recado curto que o canal manda quando algo muda na sua conta lá (pedido novo, anúncio alterado, envio que andou). O BemAqui guarda só o assunto e o número.'
export const IGNORED_DICA = 'O aviso chegou, mas não havia o que fazer agora (por exemplo, conta pausada). O motivo aparece na linha. Nada se perde: a conferência automática busca o que mudou.'

/** Assunto em português a partir do tópico neutro. */
const SUBJECTS: Record<string, string> = {
  order: 'Pedido',
  listing: 'Anúncio',
  shipment: 'Envio',
  payment: 'Pagamento',
  claim: 'Reclamação',
  question: 'Pergunta',
}

export function noticeSubject(subject: string): string {
  return SUBJECTS[subject] ?? 'Outro'
}

interface NoticeLook { tone: StatusTone; label: string }

const LOOKS: Record<string, NoticeLook> = {
  Received: { tone: 'info', label: 'Recebido' },
  Processed: { tone: 'ok', label: 'Processado' },
  Ignored: { tone: 'neutral', label: 'Ignorado' },
  Failed: { tone: 'warn', label: 'Tentando de novo' },
  DeadLettered: { tone: 'crit', label: 'Parado' },
}

export function noticeLook(status: string): NoticeLook {
  return LOOKS[status] ?? { tone: 'neutral', label: status }
}

export const REPROCESS = 'Processar de novo'
export const REPROCESSED = 'Aviso enviado para processar de novo'
