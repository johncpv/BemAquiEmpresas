import type { QuoteCostDetail, QuoteDetail } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { contributionMargin, QUOTE_DICAS } from './quotes'
import { totalsLines } from './subscriptions'

const pct = (v: number) => `${v.toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}%`

/** Rodapé fixo de totais (CA 15): custo, preço, margem e modo; sem quotes.view_cost, só o preço. PRC-03: despesas e margem de contribuição, quando há despesas. */
export function QuoteTotals({ quote, costs }: { quote: QuoteDetail; costs?: QuoteCostDetail }) {
  const margin = costs?.marginPct
  return (
    <div aria-live="polite" className="sticky bottom-20 z-10 md:bottom-4 mt-4 flex flex-wrap items-center gap-x-6 gap-y-1 rounded-md border border-border bg-card px-4 py-2 text-sm shadow-sm">
      {costs ? <span>Custo total <Money value={costs.totalCost} className="font-semibold" /></span> : null}
      {/* REC-01a CA 4: com plano, "à vista/marcos" e "mensalidade" em linhas separadas, nunca somados. */}
      {totalsLines(quote.totalPrice, quote.monthlyTotal).map((l) => <span key={l.label}>{l.label} <Money value={l.value} className="font-semibold" />{l.label === 'Mensalidade' ? '/mês' : ''}</span>)}
      {costs ? <span>Margem <b className="tabular-nums">{margin === null || margin === undefined ? '—' : pct(margin)}</b></span> : null}
      {costs && (costs.totalExpenses ?? 0) > 0 ? <span>Despesas <Money value={costs.totalExpenses ?? 0} className="font-semibold" /><Dica nome="Despesas por dentro" texto={QUOTE_DICAS.despesas} /></span> : null}
      {costs && (costs.totalExpenses ?? 0) > 0 && quote.totalPrice > 0 ? <span>Margem de contribuição <b className="tabular-nums">{pct(contributionMargin(quote.totalPrice, costs.totalCost, costs.totalExpenses ?? 0))}</b></span> : null}
      {costs ? <span className="text-muted-foreground">{costs.pricingMode === 'Markup' ? 'Markup sobre o custo' : 'Margem sobre o preço'}</span> : null}
      {margin !== null && margin !== undefined && margin < 0 ? <StatusChip tone="crit">Preço abaixo do custo</StatusChip> : null}
    </div>
  )
}
