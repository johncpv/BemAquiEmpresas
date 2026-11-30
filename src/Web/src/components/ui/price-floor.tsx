import { useState } from 'react'
import { ApiError } from '@/api/http'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { PRICE_FLOOR_DICA, type PriceFloorInfo, priceFloorState } from './price-floor-state'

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
