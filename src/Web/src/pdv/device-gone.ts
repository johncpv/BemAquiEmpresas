import { ApiError } from '@/api/http'

/**
 * O aparelho deixou de ser o caixa ativo no servidor: bloqueado (`device_revoked`), trocado por outro aparelho no mesmo caixa ou o caixa refeito
 * (`device_replaced`), ou o servidor não conhece mais o aparelho (`device_not_registered`, por exemplo depois de restaurar o banco). Em todos, o
 * caixa pede um novo registro; as vendas guardadas no aparelho ficam na fila de saída e seguem a regra de quarentena e pendências.
 */
export type DeviceGone = 'revoked' | 'replaced' | 'unregistered'

export const DEVICE_GONE_TITLE = 'Este aparelho não está mais ligado a este caixa.'
export const DEVICE_GONE_HINT =
  'Ele foi bloqueado, trocado por outro aparelho ou o caixa foi refeito no servidor. As vendas que ainda não subiram continuam guardadas aqui e sobem depois do novo registro, para conferência. Para voltar a vender, registre o aparelho de novo.'

export function deviceGoneOf(error: unknown): DeviceGone | null {
  if (!(error instanceof ApiError)) return null
  // Bloqueado ou vencido: 401 no filtro do aparelho e 403 no aperto de mão (PosSyncService).
  if ((error.status === 401 || error.status === 403) && error.code === 'device_revoked') return 'revoked'
  if (error.status === 401 && error.code === 'device_not_registered') return 'unregistered'
  if (error.status === 403 && error.code === 'device_replaced') return 'replaced'
  return null
}

/**
 * O aperto de mão recusado por causa do aparelho: `blocked` ("Este aparelho não está mais ligado a este caixa.") quando ele foi bloqueado ou
 * trocado, ou quando o servidor não o conhece mais e ele já foi caixa aqui (tem o aperto de mão guardado: o banco foi restaurado ou o aparelho
 * apagado); `unregistered` ("ainda não é um caixa") quando nunca foi. Null: outro erro.
 */
export function handshakeRefusal(error: unknown, wasRegister: boolean): 'blocked' | 'unregistered' | null {
  const gone = deviceGoneOf(error)
  if (!gone) return null
  return gone !== 'unregistered' || wasRegister ? 'blocked' : 'unregistered'
}

const listeners = new Set<(gone: DeviceGone) => void>()

/** A tela do caixa ouve: a sincronização em segundo plano (subida e descida) descobriu que o aparelho não é mais o caixa ativo. */
export function onDeviceGone(listener: (gone: DeviceGone) => void): () => void {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

/** Avisa a tela se o erro diz que o aparelho não é mais o caixa ativo. Devolve se avisou. */
export function reportDeviceError(error: unknown): boolean {
  const gone = deviceGoneOf(error)
  if (!gone) return false
  for (const listener of [...listeners]) listener(gone)
  return true
}
