import { Link } from '@tanstack/react-router'
import { useGetChannelResultMonth } from '@/api/generated/bemaqui'
import type { ChannelResultMonthDto } from '@/api/generated/model'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import {
  BEFORE_TAX, confirmedPhrase, FEES_TO_CONFIRM, monthPhrase, NO_COST, NO_FINANCE, NO_SALES_MONTH, noCostPhrase, outsidePhrase, PREVIEW, RESULT_DICAS, RESULT_ERROR, SEE_RESULT,
} from './results'

/**
 * A frase do mês no topo da visão geral (MKT-00n CA 14 e 19): "Este mês no {canal}: vendeu R$ X, sobrou R$ Y (Z%)", por conta, com o chip "Previsto" enquanto
 * nem tudo é realizado e "N% já confirmado pelo repasse". Sem `sales.view_cost`, só "vendeu R$ X". O nome do canal vem do conector.
 */
export function ChannelMonthResult() {
  const query = useGetChannelResultMonth()
  if (query.isPending) return <div className="mb-4 space-y-2" aria-busy="true" aria-label="Resultado do mês"><Skeleton className="h-14" /></div>
  if (query.isError || !query.data) return <ErrorState className="mb-4" title={RESULT_ERROR} message="O resto da visão geral continua funcionando." onRetry={() => void query.refetch()} />
  return <MonthResultView month={query.data} />
}

export function MonthResultView({ month }: { month: ChannelResultMonthDto }) {
  if (month.accounts.length === 0) return null
  return (
    <section aria-label="Resultado do mês" className="mb-4 space-y-2">
      <ul className="grid gap-3 sm:grid-cols-2">
        {month.accounts.map((a) => {
          const t = a.totals
          const empty = t.orders === 0
          const confirmed = month.canSeeCost && month.financeReleased ? confirmedPhrase(t.confirmedPercent) : null
          return (
            <li key={a.accountId} className="space-y-1 rounded-md border border-border bg-card p-3">
              {empty ? (
                <p className="font-semibold">{a.channelName} — {a.name}: {NO_SALES_MONTH}</p>
              ) : (
                <>
                  <p className="flex flex-wrap items-center gap-2 text-base font-semibold tabular-nums">
                    {monthPhrase(a.channelName, t.revenue, t.leftoverBest, t.pctBest, month.canSeeCost)}
                    {month.canSeeCost && !t.allFinal ? <span className="inline-flex items-center"><StatusChip tone="info">{PREVIEW}</StatusChip><Dica nome="Previsto × realizado" texto={RESULT_DICAS.previstoRealizado} /></span> : null}
                  </p>
                  {/* Revisão M1 e M2: o que ficou fora da sobra aparece junto da frase. */}
                  {month.canSeeCost && (t.noCostOrders > 0 || t.missingTaxOrders > 0 || (t.feesToConfirmOrders ?? 0) > 0) ? (
                    <p className="flex flex-wrap items-center gap-2 text-sm">
                      {t.noCostOrders > 0 ? <StatusChip tone="warn">{NO_COST}</StatusChip> : null}
                      {t.missingTaxOrders > 0 ? <StatusChip tone="warn">{BEFORE_TAX}</StatusChip> : null}
                      {(t.feesToConfirmOrders ?? 0) > 0 ? <StatusChip tone="warn">{FEES_TO_CONFIRM}</StatusChip> : null}
                      <span className="tabular-nums text-muted-foreground">{[noCostPhrase(t.noCostOrders), outsidePhrase(t.noCostRevenue, t.feesToConfirmRevenue)].filter(Boolean).join(' · ')}</span>
                    </p>
                  ) : null}
                  <p className="text-xs text-muted-foreground">{a.name}</p>
                  {confirmed ? <p className="text-sm tabular-nums">{confirmed}</p> : null}
                  {month.canSeeCost && !month.financeReleased ? <p className="text-sm text-muted-foreground">{NO_FINANCE}</p> : null}
                </>
              )}
              <Link to="/app/canais/resultado" search={{ conta: a.accountId } as never} className="inline-block text-sm font-semibold text-primary">{SEE_RESULT}</Link>
            </li>
          )
        })}
      </ul>
    </section>
  )
}
