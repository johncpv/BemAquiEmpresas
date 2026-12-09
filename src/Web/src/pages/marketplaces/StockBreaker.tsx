import { useQueryClient } from '@tanstack/react-query'
import { type ReactNode, useState } from 'react'
import { getGetChannelStockBreakerQueryKey, setChannelStockBreaker, useGetChannelStockBreaker } from '@/api/generated/bemaqui'
import type { StockBreakerDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { parseFactor, parseLimit, SEND, SEND_DICAS } from './stock'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums disabled:opacity-70 aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const num = (v: number) => new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 2 }).format(v)

/**
 * Limites do envio de estoque na aba Parâmetros (MKT-00g2 CA 15, 16 e 19), com a dica "Acima disto, o envio espera alguém conferir". Todos leem; só quem tem
 * <c>marketplaces.approve</c> muda. Os limites nunca desligam: o teto e o piso vêm do servidor.
 */
export function StockBreaker({ accountId }: { accountId: string }) {
  const query = useGetChannelStockBreaker(accountId)
  const title = <h2 className="inline-flex items-center font-semibold">{SEND.breaker}<Dica nome={SEND.breaker} texto={SEND_DICAS.limites} /></h2>
  if (query.isPending) return <section aria-busy="true" className="mt-6 max-w-xl space-y-2">{title}<Skeleton className="h-24" /></section>
  if (query.isError || !query.data) return <section className="mt-6 max-w-xl space-y-2">{title}<ErrorState title="Não foi possível carregar os limites" message="Tente de novo em instantes." onRetry={() => void query.refetch()} /></section>
  return <BreakerForm key={query.data.version} accountId={accountId} data={query.data} title={title} />
}

function BreakerForm({ accountId, data, title }: { accountId: string; data: StockBreakerDto; title: ReactNode }) {
  const canApprove = useCan('marketplaces.approve')
  const client = useQueryClient()
  const [units, setUnits] = useState(String(data.stockRiseLimitUnits))
  const [factor, setFactor] = useState(num(data.stockRiseLimitFactor))
  const [batch, setBatch] = useState(String(data.publishBatchLimit))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const u = parseLimit(units, data.riseUnitsCeiling, 'unidades')
  const f = parseFactor(factor, data.riseFactorCeiling)
  const b = parseLimit(batch, data.batchLimitCeiling, 'anúncios')
  const invalid = typeof u === 'string' || typeof f === 'string' || typeof b === 'string'
  const save = async () => {
    if (invalid) return
    setBusy(true)
    setError(undefined)
    try {
      const next = await setChannelStockBreaker(accountId, { stockRiseLimitUnits: u, stockRiseLimitFactor: f, publishBatchLimit: b, version: data.version })
      client.setQueryData(getGetChannelStockBreakerQueryKey(accountId), next)
      notifySuccess(SEND.breakerSaved)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <form aria-label={SEND.breaker} className="mt-6 max-w-xl space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); void save() }}>
      {title}
      <p className="text-sm text-muted-foreground">{SEND.breakerHint}.</p>
      <FormError message={error} />
      <Field label={SEND.riseUnits} hint={`De 1 a ${data.riseUnitsCeiling}.`} error={canApprove && typeof u === 'string' ? u : undefined}>
        {(p) => <input {...p} inputMode="numeric" value={units} disabled={!canApprove} onChange={(e) => setUnits(e.target.value)} className={input} />}
      </Field>
      <Field label={SEND.riseFactor} hint={`De 1,1 a ${num(data.riseFactorCeiling)}; vale para altas de 10 unidades ou mais.`} error={canApprove && typeof f === 'string' ? f : undefined}>
        {(p) => <input {...p} inputMode="decimal" value={factor} disabled={!canApprove} onChange={(e) => setFactor(e.target.value)} className={input} />}
      </Field>
      <Field label={SEND.batchLimit} hint={`De 1 a ${data.batchLimitCeiling}. Acima disto, a conferência retém as altas.`} error={canApprove && typeof b === 'string' ? b : undefined}>
        {(p) => <input {...p} inputMode="numeric" value={batch} disabled={!canApprove} onChange={(e) => setBatch(e.target.value)} className={input} />}
      </Field>
      {canApprove
        ? <button type="submit" className={primary} disabled={busy || invalid}>{SEND.saveBreaker}</button>
        : <p className="text-xs text-muted-foreground">Só quem aprova os envios muda os limites.</p>}
    </form>
  )
}
