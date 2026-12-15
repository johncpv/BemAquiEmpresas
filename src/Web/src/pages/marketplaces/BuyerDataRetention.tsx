import { useState } from 'react'
import { useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { getGetBuyerDataRetentionQueryKey, saveBuyerDataRetention, useGetBuyerDataRetention } from '@/api/generated/bemaqui'
import type { BuyerDataRetentionView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { NEXT_ACCESS, NEXT_GROUP, PROTECTED_DICA, RETENTION_LABEL, retentionError } from './buyerData'

const input = 'min-h-11 w-28 rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Prazo para eliminar os dados do comprador (MKT-00o CA 6 e 14): um por empresa, de 30 a 365 dias, com o efeito em uma frase. Depois de salvar, o próximo
 * passo é ver quem tem acesso ao dado e, na primeira vez, criar o grupo Expedição (sugerido pelo seed).
 */
export function BuyerDataRetention() {
  const query = useGetBuyerDataRetention()
  return (
    <section aria-label="Dados do comprador" className="mt-4 max-w-xl space-y-3 rounded-md border border-border bg-card p-4">
      <h2 className="flex items-center gap-1 font-semibold">Dados do comprador<Dica nome="Dado protegido" texto={PROTECTED_DICA} /></h2>
      {query.isPending ? <Skeleton className="h-16" /> : null}
      {query.isError ? <ErrorState title="Não foi possível carregar o prazo." message="Tente de novo." onRetry={() => void query.refetch()} /> : null}
      {query.data ? <RetentionForm key={query.data.version} view={query.data} /> : null}
    </section>
  )
}

function RetentionForm({ view }: { view: BuyerDataRetentionView }) {
  const canEdit = useCan('marketplaces.edit')
  const client = useQueryClient()
  const navigate = useNavigate()
  const [days, setDays] = useState(String(view.days))
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [next, setNext] = useState<{ firstTime: boolean } | null>(null)
  const save = async () => {
    const value = Number(days)
    const invalid = retentionError(value, view.minDays, view.maxDays)
    if (invalid) {
      setError(invalid)
      return
    }
    setSaving(true)
    setError(null)
    try {
      const saved = await saveBuyerDataRetention({ days: value, version: view.configured ? view.version : null })
      notifySuccess('Prazo salvo')
      setNext({ firstTime: !view.configured })
      client.setQueryData(getGetBuyerDataRetentionQueryKey(), saved)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <div className="space-y-3">
      <label className="block text-sm font-medium">
        {RETENTION_LABEL}
        <span className="mt-1 flex flex-wrap items-center gap-2">
          <input className={input} type="number" inputMode="numeric" min={view.minDays} max={view.maxDays} value={days} disabled={!canEdit}
            onChange={(e) => setDays(e.target.value)} aria-invalid={error ? true : undefined} aria-describedby="prazo-efeito" />
          {canEdit ? <button type="button" className={primary} disabled={saving} onClick={() => void save()}>Salvar prazo</button> : null}
        </span>
      </label>
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      <p id="prazo-efeito" className="text-sm text-muted-foreground">{view.effect}</p>
      {!view.configured ? <p className="text-xs text-muted-foreground">Padrão de {view.defaultDays} dias até a empresa escolher.</p> : null}
      {next ? (
        <NextSteps onDismiss={() => setNext(null)} steps={[
          { label: NEXT_ACCESS, onSelect: () => void navigate({ to: '/app/acessos/grupos' }) },
          ...(next.firstTime ? [{ label: NEXT_GROUP, onSelect: () => void navigate({ to: '/app/acessos/grupos', search: { sugerido: 'expedicao' } as never }) }] : []),
        ]} />
      ) : null}
    </div>
  )
}
