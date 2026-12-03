import { useState } from 'react'
import { addQuoteItem, removeQuoteItem, updateQuoteItem } from '@/api/generated/bemaqui'
import type { QuoteCostDetail, QuoteDetail, QuoteItemView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput, QuantityInput } from '@/components/form/inputs'
import { Money } from '@/components/ui/money'
import { Tag } from '@/components/ui/tag'
import { BelowMinimumChip, MinimumPrice } from '@/components/ui/price-floor'
import { Dica } from '@/help/Dica'
import { ConfigurationBlock } from './ConfigurationBlock'
import { ConfigurePanel } from './ConfigurePanel'
import { CostEditor } from './CostEditor'
import { SubscriptionTermsBlock } from './SubscriptionTermsBlock'
import { ITEM_KINDS, pctLabel, priceSourceLabel, QUOTE_DICAS } from './quotes'

interface Props { quote: QuoteDetail; item: QuoteItemView; costs?: QuoteCostDetail; editable: boolean; canConfigure?: boolean; refresh: () => Promise<void> }

/**
 * Um item (CA 7, 14): descrição, quantidade e preço; preço digitado à mão com "Voltar ao sugerido"; composição expansível. PRC-03: chip de origem do
 * preço ("Da tabela", "Sugerido", "Digitado à mão") e, no preço da tabela, o sugerido ao lado com "Usar sugerido" (só para quem vê custo).
 */
export function ItemCard({ quote, item, costs, editable, canConfigure = false, refresh }: Props) {
  const [panel, setPanel] = useState(false)
  const [description, setDescription] = useState(item.description)
  const [quantity, setQuantity] = useState<string | null>(String(item.quantity))
  const [price, setPrice] = useState<string | null>(String(item.unitPrice))
  const [open, setOpen] = useState(false)
  const [error, setError] = useState<string | undefined>()
  const cost = costs?.items.find((c) => c.itemId === item.id)
  const source = priceSourceLabel(item.priceSource, item.priceOverridden, item.priceListName)
  const run = async (action: () => Promise<unknown>) => {
    setError(undefined)
    try { await action(); await refresh() } catch (e) { setError(e instanceof ApiError ? e.message : 'Não foi possível salvar o item.') }
  }

  const body = (unitPrice: number | null, resetPrice = false) => ({ kind: item.kind, itemId: item.itemId ?? null, description: description.trim(), quantity: quantity ? Number(quantity) : 0, unitPrice, resetPrice, version: quote.version })
  const priceChanged = price !== String(item.unitPrice)
  const keep = item.priceOverridden ? item.unitPrice : null
  return (
    <li className="space-y-2 rounded-md border border-border bg-card p-3">
      <div className="grid gap-2 sm:grid-cols-[3rem_minmax(0,2fr)_7rem_9rem_8rem_auto] sm:items-end">
        <span className="text-xs text-muted-foreground">#{item.sequence} {item.isSubscription ? <Tag>Assinatura</Tag> : ITEM_KINDS.find((k) => k.value === item.kind)?.label}</span>
        <label className="space-y-1 text-xs font-medium">Descrição<input value={description} disabled={!editable} maxLength={300} onChange={(e) => setDescription(e.target.value)} className={inputClass} /></label>
        <label className="space-y-1 text-xs font-medium">Quantidade{item.unitCode ? ` (${item.unitCode})` : ''}<QuantityInput value={quantity} disabled={!editable || !!item.isSubscription} onChange={setQuantity} /></label>
        <label className="space-y-1 text-xs font-medium">{item.isSubscription ? 'Mensalidade' : 'Preço unitário'}<MoneyInput value={price} disabled={!editable} onChange={setPrice} /></label>
        <span className="text-right text-sm">Total <Money value={item.total} className="font-semibold" /></span>
        {editable ? (
          <span className="flex flex-wrap justify-end gap-1">
            <button type="button" onClick={() => void run(() => updateQuoteItem(quote.id, item.id, body(priceChanged ? Number(price ?? 0) : keep)))} className="rounded-md border border-border px-2 py-1 text-xs font-semibold">Salvar item</button>
            <button type="button" onClick={() => void run(() => addQuoteItem(quote.id, body(keep)))} className="rounded-md border border-border px-2 py-1 text-xs font-semibold">Duplicar item</button>
            <button type="button" onClick={() => void run(() => removeQuoteItem(quote.id, item.id, { version: quote.version }))} aria-label={`Remover item ${item.sequence}`} className="rounded-md border border-border px-2 py-1 text-xs font-semibold">Remover</button>
          </span>
        ) : null}
      </div>
      <div className="flex flex-wrap items-center gap-2 text-xs">
        {item.itemId && item.itemName ? <span className="text-muted-foreground">Item cadastrado: {item.itemName}</span> : null}
        {/* PRC-04 CA 4: o mínimo do item e o chip quando o preço fica abaixo. */}
        {item.belowMinimum ? <BelowMinimumChip minimum={item.minimumPrice ?? null} /> : null}
        {item.minimumPrice != null ? <MinimumPrice value={item.minimumPrice} /> : null}
        {source ? <span className="inline-flex items-center"><Tag>{source}</Tag><Dica nome={source} texto={item.priceSource === 'PriceList' ? QUOTE_DICAS.tabela : source === 'Sugerido' ? QUOTE_DICAS.sugerido : QUOTE_DICAS.digitado} /></span> : null}
        {item.priceOverridden && item.priceSource === 'PriceList' && cost?.suggestedPrice != null ? <span className="text-muted-foreground">Sugerido <Money value={cost.suggestedPrice} /></span> : null}
        {item.priceOverridden && editable && (item.priceSource !== 'PriceList' || cost) ? <button type="button" onClick={() => void run(() => updateQuoteItem(quote.id, item.id, body(null, true)))} className="font-semibold text-primary hover:underline">{item.priceSource === 'PriceList' ? 'Usar sugerido' : 'Voltar ao sugerido'}</button> : null}
        {cost && costs ? <span className="text-muted-foreground">Custo unitário <Money value={cost.unitCost} /> · {pctLabel(costs.pricingMode, cost.effectivePct)}</span> : null}
        {cost ? <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)} className="font-semibold text-primary hover:underline">{open ? 'Fechar composição' : 'Composição de custo'}</button> : null}
      </div>
      {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
      {/* REC-01a CA 2: o plano abre as condições da assinatura já preenchidas. */}
      {item.configuration ? <ConfigurationBlock quote={quote} item={item} configuration={item.configuration} editable={editable} refresh={refresh} /> : null}
      {!item.configuration && canConfigure && editable && item.kind !== 'Service' && !item.isSubscription ? <button type="button" onClick={() => setPanel(true)} className="text-xs font-semibold text-primary hover:underline">Configurar</button> : null}
      {panel ? <ConfigurePanel quoteId={quote.id} version={quote.version} item={item} open={panel} onOpenChange={setPanel} onApplied={refresh} /> : null}
      {item.isSubscription ? <SubscriptionTermsBlock quoteId={quote.id} itemId={item.id} version={quote.version} editable={editable} refresh={refresh} /> : null}
      {open && cost && costs ? <CostEditor quoteId={quote.id} itemId={item.id} cost={cost} mode={costs.pricingMode} defaultPct={costs.defaultPct ?? null} version={quote.version} editable={editable} onSaved={refresh} /> : null}
    </li>
  )
}
