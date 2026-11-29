import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import {
  applyProductSuggestedPrice, getListProductPriceHistoryQueryKey, useGetItemCostSheet, useGetProductPriceSuggestion, useListPriceLists,
} from '@/api/generated/bemaqui'
import type { ProductDetail } from '@/api/generated/model'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { NextSteps } from '@/components/ui/next-steps'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatMoney } from '@/lib/format'
import { Can } from '@/pages/ModuleGate'
import { formatPct } from '@/pages/pricing/pricing'
import { SUGGESTION_DICAS, formatPoints, impactOf, toneOf } from './price-suggestion'

/**
 * Formação de preço no produto (CAT-08): a ficha do item ligado (custo de referência, sugerido, mínimo) contra o preço da tabela escolhida, a
 * margem atual e "Aplicar sugerido" com a prévia do impacto. Só aparece com a política configurada e pricing.view (quem chama confere).
 */
export function PriceSuggestionPanel({ product, onApplied, onCompleteSheet }: {
  product: ProductDetail; onApplied: (p: ProductDetail) => void; onCompleteSheet: () => void
}) {
  const client = useQueryClient()
  const lists = useListPriceLists()
  const [listId, setListId] = useState(product.priceListId)
  const query = useGetProductPriceSuggestion(product.id, { priceListId: listId })
  // A ficha salva na seção "Custo e preço" muda o sugerido: recarrega quando a versão dela muda.
  const sheet = useGetItemCostSheet(product.itemId)
  const sheetVersion = sheet.data ? `${String(sheet.data.version)}-${String(sheet.data.saved)}` : null
  const { refetch } = query
  useEffect(() => { if (sheetVersion) void refetch() }, [sheetVersion, refetch])
  const [applied, setApplied] = useState(false)

  const activeLists = lists.data ?? []
  const view = query.data
  const impact = view ? impactOf(view) : null

  return (
    <aside aria-labelledby="formacao-preco" className="space-y-3 rounded-md border border-border bg-card p-4">
      <h2 id="formacao-preco" className="text-base font-semibold">Formação de preço</h2>
      {activeLists.length > 1 ? (
        <Field label="Tabela" size="md">
          {(p) => (
            <select {...p} value={listId} onChange={(e) => { setListId(e.target.value); setApplied(false) }} className={inputClass}>
              {activeLists.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
            </select>
          )}
        </Field>
      ) : null}
      {query.isPending ? <Skeleton className="h-40" /> : query.isError || !view ? (
        <ErrorState title="Não foi possível carregar a formação de preço." message="Verifique a conexão e tente de novo." onRetry={() => void query.refetch()} />
      ) : (
        <>
          <dl className="grid grid-cols-2 gap-x-3 gap-y-2 text-sm">
            <dt className="text-muted-foreground">Preço na tabela</dt>
            <dd className="text-right tabular-nums">{view.currentPrice == null ? 'Sem preço' : formatMoney(view.currentPrice)}</dd>
            <dt className="flex items-center text-muted-foreground">Custo de referência<Dica nome="Custo de referência" texto={SUGGESTION_DICAS.referencia} /></dt>
            <dd className="text-right tabular-nums">{view.referenceCost == null ? 'Sem custo' : formatMoney(view.referenceCost)}</dd>
            <dt className="text-muted-foreground">Sugerido</dt>
            <dd className="text-right font-semibold tabular-nums">{view.suggestedPrice == null ? '—' : formatMoney(view.suggestedPrice)}</dd>
            <dt className="flex items-center text-muted-foreground">Mínimo<Dica nome="Preço mínimo" texto={SUGGESTION_DICAS.minimo} /></dt>
            <dd className="text-right tabular-nums">{view.minimumPrice == null ? 'Sem mínimo' : formatMoney(view.minimumPrice)}</dd>
            <dt className="flex items-center text-muted-foreground">Margem atual<Dica nome="Margem atual" texto={SUGGESTION_DICAS.margem} /></dt>
            <dd className="text-right">{view.currentMarginPct == null ? '—' : <StatusChip tone={toneOf(view)}>{formatPct(view.currentMarginPct)}</StatusChip>}</dd>
          </dl>
          <p className="text-xs text-muted-foreground">
            {view.sheetRevision == null ? 'Sem ficha gravada: o item entra pelo próprio custo.' : `Ficha versão ${String(view.sheetRevision)}.`} Tabela {view.priceListName}, versão {String(view.priceListVersion)}.
          </p>
          {view.referenceCost == null ? (
            <div className="space-y-2">
              <p role="status" className="text-sm">Sem custo de referência: sem ele não há sugerido nem margem.</p>
              <button type="button" onClick={onCompleteSheet} className="min-h-11 text-sm font-semibold text-primary">Completar a ficha de custo</button>
            </div>
          ) : null}
          {view.marginTone === 'Crit' && view.minimumPrice != null ? (
            <p role="status" className="text-xs font-semibold text-crit-ink">O preço da tabela está abaixo do mínimo ({formatMoney(view.minimumPrice)}).</p>
          ) : null}
          {impact ? (
            <Can perm="catalog.edit_price">
              <ConfirmDialog verb="Aplicar sugerido" done="Sugerido aplicado" title={`Aplicar o sugerido em ${product.saleName}`}
                description={`Tabela ${view.priceListName}. A versão da tabela sobe e o histórico guarda o preço anterior, quem mudou e quando.`}
                impact={
                  <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-sm">
                    <dt className="text-muted-foreground">Preço</dt>
                    <dd className="tabular-nums">
                      {impact.from == null ? 'Sem preço' : formatMoney(impact.from)} → <b>{formatMoney(impact.to)}</b>
                      {impact.priceDelta == null ? null : ` (${impact.priceDelta > 0 ? '+' : '−'}${formatMoney(Math.abs(impact.priceDelta))})`}
                    </dd>
                    <dt className="text-muted-foreground">Margem</dt>
                    <dd className="tabular-nums">
                      {formatPct(impact.marginFrom)} → <b>{formatPct(impact.marginTo)}</b>{impact.marginDelta == null ? null : ` (${formatPoints(impact.marginDelta)})`}
                    </dd>
                  </dl>
                }
                onConfirm={async () => {
                  try {
                    onApplied(await applyProductSuggestedPrice(product.id, { priceListId: listId, expectedPrice: impact.to }))
                    setApplied(true)
                  } finally {
                    void query.refetch()
                    void client.invalidateQueries({ queryKey: getListProductPriceHistoryQueryKey(product.id) })
                  }
                }}
                trigger={<button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Aplicar sugerido</button>} />
            </Can>
          ) : null}
          {applied ? (
            <NextSteps steps={[{ label: 'Ver o histórico do preço', onSelect: () => document.getElementById('preco')?.scrollIntoView({ behavior: 'smooth', block: 'start' }) }]}
              onDismiss={() => setApplied(false)} />
          ) : null}
        </>
      )}
    </aside>
  )
}
