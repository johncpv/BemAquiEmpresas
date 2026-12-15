import type { StatusTone } from '@/components/ui/status-chip'

/** Situação da liberação (LIB-01 CA 7; ADR 0064 §5), igual à do servidor. */
export type ReleaseState = 'NotReleased' | 'Pending' | 'Released' | 'ReleasedWithoutRequest' | 'Refused' | 'Suspended'

const STATES: Record<ReleaseState, { tone: StatusTone; label: string }> = {
  NotReleased: { tone: 'neutral', label: 'Não liberada' },
  Pending: { tone: 'info', label: 'Aguardando o BemAqui' },
  Released: { tone: 'ok', label: 'Liberada' },
  ReleasedWithoutRequest: { tone: 'ok', label: 'Liberada (sem pedido registrado)' },
  Refused: { tone: 'crit', label: 'Recusada' },
  Suspended: { tone: 'warn', label: 'Suspensa' },
}

export function releaseState(state: string): { tone: StatusTone; label: string } {
  return STATES[state as ReleaseState] ?? STATES.NotReleased
}

export function isReleased(state: string): boolean {
  return state === 'Released' || state === 'ReleasedWithoutRequest'
}

/** Situação do pedido no painel da plataforma. */
const REQUESTS: Record<string, { tone: StatusTone; label: string }> = {
  Pending: { tone: 'info', label: 'Pendente' },
  Approved: { tone: 'ok', label: 'Aprovado' },
  Refused: { tone: 'crit', label: 'Recusado' },
  Invalidated: { tone: 'neutral', label: 'Caiu' },
  Suspended: { tone: 'warn', label: 'Suspenso' },
}

export function requestStatus(status: string, manual = false): { tone: StatusTone; label: string } {
  if (manual) return { tone: 'warn', label: 'Suspensão sem pedido' }
  return REQUESTS[status] ?? REQUESTS.Pending
}

export const KIND_LABEL: Record<string, string> = { bank: 'Cobrança real', fiscal: 'Emissão com valor fiscal' }

export const MIN_REASON = 10
