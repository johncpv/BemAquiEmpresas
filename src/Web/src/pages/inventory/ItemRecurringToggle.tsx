import { useState } from 'react'
import { setItemRecurring } from '@/api/generated/bemaqui'
import type { ItemDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Dica } from '@/help/Dica'
import { useNavigation } from '@/navigation/navigation-context'
import { useCan } from '@/pages/use-can'

/**
 * "Cobrança recorrente (assinatura)" no item de Serviço (REC-01a CA 1): só com as Assinaturas liberadas e quem edita o estoque. Desmarcar não muda as
 * assinaturas já criadas.
 */
export function ItemRecurringToggle({ item, onSaved }: { item: ItemDetail; onSaved: (item: ItemDetail) => void }) {
  const { all } = useNavigation()
  const released = !!all.find((m) => m.code === 'subscriptions' && !m.locked)
  const canEdit = useCan('inventory.edit')
  const [error, setError] = useState<string | undefined>()
  if (!released || item.type !== 'Service') return null
  const toggle = async (on: boolean) => {
    setError(undefined)
    try { onSaved(await setItemRecurring(item.id, { isRecurring: on })) } catch (e) { setError(e instanceof ApiError ? e.message : 'Não foi possível salvar.') }
  }
  return (
    <span className="inline-flex flex-wrap items-center gap-1 text-sm">
      <label className="inline-flex items-center gap-1">
        <input type="checkbox" checked={!!item.isRecurring} disabled={!canEdit} onChange={(e) => void toggle(e.target.checked)} />
        Cobrança recorrente (assinatura)
      </label>
      <Dica nome="Cobrança recorrente" texto="O serviço vira um plano: no orçamento, a linha passa a ser uma assinatura com mensalidade. Desmarcar não muda as assinaturas já criadas." />
      {error ? <span role="alert" className="text-xs text-crit-ink">{error}</span> : null}
    </span>
  )
}
