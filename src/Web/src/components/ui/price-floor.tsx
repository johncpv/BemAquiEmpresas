import { useState } from 'react'
import { ApiError } from '@/api/http'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'

/** Situação do preço abaixo do mínimo no documento (PRC-04), como o servidor devolve no orçamento e no pedido. */
export interface PriceFloorInfo {
  belowCount: number
  requestedByYou: boolean
  requestedBy?: string | null
  requestedAt?: string | null
  approvedBy?: string | null
  approvedAt?: string | null
  selfApproved: boolean
}

export const PRICE_FLOOR_DICA =
  'O mínimo vem da Precificação (margem mínima da política, da categoria ou do item, ou o mínimo fixo da ficha). Abaixo dele, o documento só segue com a aprovação de outra pessoa que aprova.'

export type PriceFloorAction = 'request' | 'approve' | null

/**
 * O que a faixa mostra (CA 4, 7 e 8): aprovado (quem e se foi "Autoaprovado"), aguardando (quem pediu) ou abaixo sem pedido; e a ação certa para o
 * papel: quem aprova e não pediu, "Aprovar preço"; quem edita, "Pedir aprovação" (uma vez); quem pediu e aprova, nada (outra pessoa aprova).
 */
export function priceFloorState(floor: PriceFloorInfo, can: { edit: boolean; approve: boolean }): { text: string; action: PriceFloorAction; tone: 'ok' | 'warn' } {
  const n = floor.belowCount
  const items = n === 1 ? '1 item abaixo do preço mínimo' : `${n} itens abaixo do preço mínimo`
  if (floor.approvedBy) {
    return { tone: 'ok', action: null, text: `${items}: preço aprovado por ${floor.approvedBy}${floor.selfApproved ? ' (Autoaprovado: não há outro aprovador)' : ''}.` }
  }
  if (can.approve && !floor.requestedByYou) {
    return { tone: 'warn', action: 'approve', text: `${items}${floor.requestedBy ? `, pedido por ${floor.requestedBy}` : ''}. Confira e aprove o preço para o documento seguir.` }
  }
  if (floor.requestedAt) {
    return { tone: 'warn', action: null, text: `${items}. Aprovação pedida${floor.requestedBy ? ` por ${floor.requestedBy}` : ''}: quem aprova foi avisado. Você pode continuar editando.` }
  }
  return {
    tone: 'warn', action: can.edit ? 'request' : null,
    text: `${items}. Para seguir, outra pessoa que aprova precisa aprovar o preço${can.approve ? ' (você pediu este preço)' : ''}.`,
  }
}

/** Chip da linha (CA 4): "Abaixo do mínimo" com o valor do mínimo na dica. */
export function BelowMinimumChip({ minimum }: { minimum?: number | null }) {
  return (
    <span className="inline-flex items-center">
      <StatusChip tone="warn">Abaixo do mínimo</StatusChip>
      <Dica nome="Abaixo do mínimo" texto={`Mínimo ${minimum != null ? new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' }).format(minimum) : ''}. ${PRICE_FLOOR_DICA}`} />
    </span>
  )
}

/** Mínimo ao lado do preço da linha (quando há). */
export function MinimumPrice({ value }: { value?: number | null }) {
  return value != null ? <span className="text-xs text-muted-foreground">Mínimo <Money value={value} /></span> : null
}

/**
 * Faixa do documento (CA 4 e 7): o texto e o próximo passo ("Pedir aprovação" ou "Aprovar preço"), com carregando e erro. O vendedor não trava:
 * pedir avisa quem aprova e ele segue editando.
 */
export function PriceFloorBanner({ floor, canEdit, canApprove, onRequest, onApprove }: {
  floor: PriceFloorInfo | null | undefined
  canEdit: boolean
  canApprove: boolean
  onRequest: () => Promise<unknown>
  onApprove: () => Promise<unknown>
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState<string | null>(null)
  if (!floor || (floor.belowCount === 0 && !floor.approvedBy)) return null
  const state = priceFloorState(floor, { edit: canEdit, approve: canApprove })
  const run = async (action: () => Promise<unknown>, ok: string) => {
    setBusy(true)
    setError(null)
    try {
      await action()
      setDone(ok)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div role="status" className={state.tone === 'ok' ? 'mb-3 rounded-md border border-ok-soft bg-ok-soft px-3 py-2 text-sm text-ok-ink' : 'mb-3 rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink'}>
      <b>Preço mínimo.</b> {state.text}<Dica nome="Preço mínimo" texto={PRICE_FLOOR_DICA} />
      {state.action ? (
        <span className="mt-2 flex flex-wrap items-center gap-2">
          <button type="button" disabled={busy} onClick={() => void run(state.action === 'approve' ? onApprove : onRequest, state.action === 'approve' ? 'Preço aprovado.' : 'Aprovação pedida.')}
            className="min-h-11 rounded-md bg-primary px-3 font-semibold text-primary-foreground disabled:opacity-60">
            {busy ? 'Enviando…' : state.action === 'approve' ? 'Aprovar preço' : 'Pedir aprovação'}
          </button>
        </span>
      ) : null}
      {error ? <p role="alert" className="mt-1 text-crit-ink">{error}</p> : null}
      {done && !error ? <p className="mt-1">{done}</p> : null}
    </div>
  )
}
