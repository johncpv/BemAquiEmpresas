import { Link } from '@tanstack/react-router'
import { useGetChannelOrderResult } from '@/api/generated/bemaqui'
import type { ChannelOrderResultDto, ChannelResultOrderRow } from '@/api/generated/model'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import {
  BEFORE_TAX, ESTIMATED_TAX, FEES_TO_CONFIRM, estimatedTaxHint, FINAL, FORMULA, formatPercent, HOW_MUCH_LEFT, INFORM_TAX, MISSING_TAX, money, NO_COST, NO_COST_PERMISSION, NO_FINANCE,
  PAYOUT_PENDING, PAYOUT_PENDING_TEXT, PREVIEW, RESULT_DICAS, RESULT_ERROR, RETRY, SEE_PAYOUTS, SEE_PRODUCT, SOON, taxLook,
} from './results'

export const RESULT_ANCHOR = 'quanto-sobrou'

/**
 * "Quanto sobrou" no pedido do canal (MKT-00n CA 5 a 13): receita − custo − tarifas do canal − imposto = sobrou, em R$ e %, com as tarifas por tipo ao expandir.
 * Previsto e realizado lado a lado quando os dois existem. Só para quem vê custo e margem (o servidor omite os valores). Carregando, erro e vazio próprios.
 */
export function ChannelOrderResult({ channelOrderId }: { channelOrderId: string }) {
  const query = useGetChannelOrderResult(channelOrderId)
  return (
    <section id={RESULT_ANCHOR} aria-label={HOW_MUCH_LEFT} className="scroll-mt-24 space-y-2 rounded-md border border-border bg-card p-3">
      <h3 className="inline-flex items-center font-semibold">{HOW_MUCH_LEFT}<Dica nome="Previsto × realizado" texto={RESULT_DICAS.previstoRealizado} /></h3>
      {query.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-6" /><Skeleton className="h-24" /></div>
        : query.isError || !query.data ? <ErrorState title={RESULT_ERROR} message={`${RETRY}; o resto do pedido continua funcionando.`} onRetry={() => void query.refetch()} />
          : <OrderResultView result={query.data} />}
    </section>
  )
}

export function OrderResultView({ result }: { result: ChannelOrderResultDto }) {
  if (!result.canSeeCost) return <p className="text-sm text-muted-foreground">{NO_COST_PERMISSION}</p>
  const row = result.row
  if (!result.hasSale || !row) return <p className="text-sm text-muted-foreground">O pedido ainda não virou venda. A conta aparece quando ele for pago e virar venda.</p>
  const hasFinal = row.leftoverFinal != null || row.feesFinal != null
  return (
    <div className="space-y-3 text-sm">
      <p className="text-xs text-muted-foreground">{FORMULA}</p>
      <div className="flex flex-wrap items-center gap-2">
        <StatusChip tone={row.stage === 'Final' ? 'ok' : 'info'}>{row.stage === 'Final' ? FINAL : PREVIEW}</StatusChip>
        <TaxChip row={row} result={result} />
        {row.noCost ? <StatusChip tone="warn">{NO_COST}</StatusChip> : null}
        {row.feesToConfirm ? <span className="inline-flex items-center"><StatusChip tone="warn">{FEES_TO_CONFIRM}</StatusChip><Dica nome={FEES_TO_CONFIRM} texto={RESULT_DICAS.tarifasAConfirmar} /></span> : null}
        {!result.financeReleased ? <span className="text-xs text-muted-foreground">{NO_FINANCE}</span> : null}
      </div>
      {row.payoutPending ? <PayoutPendingNote /> : null}
      {row.noCost ? (
        <p>
          O produto não tem custo de estoque: o pedido fica sem margem e fora da conta.{' '}
          {row.noCostProductId ? <Link to="/app/catalogo/produtos/$id" params={{ id: row.noCostProductId }} className="font-semibold text-primary">{SEE_PRODUCT}</Link> : null}
        </p>
      ) : null}
      <Composition row={row} result={result} hasFinal={hasFinal} />
      {row.taxState === 'Missing' ? <MissingTaxActions accountId={result.accountId} /> : null}
      <Link to="/app/canais/resultado" search={{ conta: result.accountId, visao: 'pedidos' } as never} className="inline-block font-semibold text-primary">Ver o resultado do canal</Link>
    </div>
  )
}

export function TaxChip({ row, result }: { row: Pick<ChannelResultOrderRow, 'taxState'>; result?: Pick<ChannelOrderResultDto, 'estimatedTaxPercentAt' | 'estimatedTaxPercentBy'> }) {
  const look = taxLook(row.taxState)
  if (!look || row.taxState === 'Invoice') return null
  return (
    <span className="inline-flex items-center">
      <StatusChip tone={look.tone}>{look.label}</StatusChip>
      {row.taxState === 'Estimated' ? <Dica nome={ESTIMATED_TAX} texto={estimatedTaxHint(result?.estimatedTaxPercentAt, result?.estimatedTaxPercentBy)} /> : null}
      {row.taxState === 'Missing' ? <Dica nome={MISSING_TAX} texto={RESULT_DICAS.semImposto} /> : null}
    </span>
  )
}

export function PayoutPendingNote() {
  return (
    <p className="flex flex-wrap items-center gap-2">
      <StatusChip tone="warn">{PAYOUT_PENDING}</StatusChip><Dica nome={PAYOUT_PENDING} texto={RESULT_DICAS.repasse} />
      <span>{PAYOUT_PENDING_TEXT}</span>
      <span className="font-semibold text-muted-foreground" aria-disabled="true" title={SOON}>{SEE_PAYOUTS}</span>
    </p>
  )
}

function MissingTaxActions({ accountId }: { accountId: string }) {
  return (
    <p className="flex flex-wrap items-center gap-3">
      <Link to="/app/canais/contas/$id" params={{ id: accountId }} search={{ aba: 'parametros' }} className="font-semibold text-primary">{INFORM_TAX}</Link>
      <span className="font-semibold text-muted-foreground" aria-disabled="true" title={SOON}>Emitir nota</span>
    </p>
  )
}

/** A composição em linhas: Previsto e, quando houver, Realizado lado a lado (CA 8). A % é sobra ÷ receita, com 1 casa. */
function Composition({ row, result, hasFinal }: { row: ChannelResultOrderRow; result: ChannelOrderResultDto; hasFinal: boolean }) {
  const missingTax = row.taxState === 'Missing'
  const cols: { key: 'e' | 'f'; label: string; fees: number | null | undefined; left: number | null | undefined; pct: number | null | undefined }[] = [
    { key: 'e', label: PREVIEW, fees: row.feesExpected, left: row.leftoverExpected, pct: row.pctExpected },
    ...(hasFinal ? [{ key: 'f' as const, label: FINAL, fees: row.feesFinal, left: row.leftoverFinal, pct: row.pctFinal }] : []),
  ]
  const tax = missingTax ? MISSING_TAX : money(row.tax)
  const diff = hasFinal && row.leftoverExpected != null && row.leftoverFinal != null ? Math.round((row.leftoverFinal - row.leftoverExpected) * 100) / 100 : null
  return (
    <table className="w-full max-w-xl">
      <caption className="sr-only">{HOW_MUCH_LEFT}</caption>
      <thead>
        <tr className="text-left text-xs text-muted-foreground">
          <th className="py-1 font-normal">Linha</th>
          {cols.map((c) => <th key={c.key} className="py-1 text-right font-normal">{c.label}</th>)}
        </tr>
      </thead>
      <tbody className="tabular-nums">
        <Line label="Receita" values={cols.map(() => money(row.revenue))} />
        {/* Revisão B7: as devoluções de todas as datas, já descontadas da receita (o custo do que voltou ao estoque sai do custo). */}
        {row.returns > 0 ? <Line label="Devolvido (já fora da receita)" values={cols.map(() => money(row.returns))} /> : null}
        <Line label="− Custo" values={cols.map(() => (row.noCost ? NO_COST : money(row.cost)))} />
        <tr className="border-t border-border">
          <td className="py-1">
            <details>
              <summary className="cursor-pointer">− Tarifas do canal</summary>
              <ul className="mt-1 space-y-0.5 text-xs text-muted-foreground" aria-label="Tarifas por tipo">
                {result.feesByKind.map((f) => <li key={f.kind}>{f.label}: {money(f.expected)}{hasFinal ? ` · ${money(f.best)}` : ''}</li>)}
              </ul>
            </details>
          </td>
          {cols.map((c) => <td key={c.key} className="py-1 text-right align-top">{money(c.fees)}</td>)}
        </tr>
        <Line label="− Imposto" values={cols.map(() => tax)} />
        <tr className="border-t border-border font-semibold">
          <td className="py-1">= Sobrou{missingTax ? <span className="block text-xs font-normal text-muted-foreground">{BEFORE_TAX}</span> : null}</td>
          {cols.map((c) => (
            <td key={c.key} className={cn('py-1 text-right', (c.left ?? 0) < 0 && 'text-crit-ink')}>
              {money(c.left)} <span className="text-xs font-normal">({formatPercent(c.pct)})</span>
            </td>
          ))}
        </tr>
        {diff != null ? <Line label="Diferença" values={cols.map((c) => (c.key === 'f' ? money(diff) : ''))} /> : null}
      </tbody>
    </table>
  )
}

function Line({ label, values }: { label: string; values: string[] }) {
  return (
    <tr className="border-t border-border">
      <td className="py-1">{label}</td>
      {values.map((v, i) => <td key={i} className="py-1 text-right">{v}</td>)}
    </tr>
  )
}
