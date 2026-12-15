import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetChannelAccountQueryKey, getGetChannelEstimatedTaxQueryKey, saveChannelEstimatedTax, useGetChannelEstimatedTax } from '@/api/generated/bemaqui'
import type { ChannelEstimatedTaxDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { estimatedTaxHint, parsePercent, RESULT_DICAS, TAX_PARAM } from './results'

const input = 'w-32 rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums disabled:opacity-70 aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * "Imposto estimado sobre a venda (%)" da conta do canal (MKT-00n CA 11): de 0 ao teto da plataforma, com duas casas; vazio volta a "Sem imposto: falta a nota".
 * Salvar exige `marketplaces.edit` (o servidor decide `canEdit`) e é auditado com antes e depois.
 */
export function ChannelEstimatedTax({ accountId }: { accountId: string }) {
  const query = useGetChannelEstimatedTax(accountId)
  if (query.isPending) return <div className="mt-6 max-w-xl" aria-busy="true" aria-label={TAX_PARAM}><Skeleton className="h-16" /></div>
  if (query.isError || !query.data) return <ErrorState className="mt-6" title="Não foi possível carregar o imposto estimado." message="O resto da conta continua funcionando." onRetry={() => void query.refetch()} />
  return <EstimatedTaxForm key={query.data.version} tax={query.data} />
}

function toText(value: number | null | undefined): string {
  return value == null ? '' : value.toLocaleString('pt-BR', { maximumFractionDigits: 2 })
}

export function EstimatedTaxForm({ tax }: { tax: ChannelEstimatedTaxDto }) {
  const client = useQueryClient()
  const [text, setText] = useState(toText(tax.percent))
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<string>()
  const [error, setError] = useState<string>()
  const value = parsePercent(text)
  const dirty = value !== (tax.percent ?? null)
  const save = async () => {
    setProblem(undefined)
    setError(undefined)
    if (Number.isNaN(value) || (value != null && (value < 0 || value > tax.max))) {
      setProblem(`Informe um percentual de 0 a ${toText(tax.max)}, com até duas casas.`)
      return
    }
    setSaving(true)
    try {
      await saveChannelEstimatedTax(tax.accountId, { percent: value, version: tax.version })
      await client.invalidateQueries({ queryKey: getGetChannelEstimatedTaxQueryKey(tax.accountId) })
      await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(tax.accountId) })
      notifySuccess('Imposto estimado salvo')
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setProblem(Object.values(e.fields).flat().join(' ') || e.message)
      else if (e instanceof ApiError && e.code === 'concurrency_conflict') setError('Outra pessoa alterou esta conta. Recarregue a página para ver os dados atuais e refaça a mudança.')
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="mt-6 max-w-xl space-y-3" aria-label={TAX_PARAM} onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <h2 className="inline-flex items-center font-semibold">{TAX_PARAM}<Dica nome={TAX_PARAM} texto={RESULT_DICAS.impostoEstimado} /></h2>
      <FormError message={error} />
      <Field label="Percentual" error={problem}
        hint={tax.percent != null ? estimatedTaxHint(tax.at, tax.by) : 'Vazio: o Resultado do canal mostra "Sem imposto: falta a nota" até o pedido ter nota.'}>
        {(p) => <input {...p} inputMode="decimal" value={text} disabled={!tax.canEdit} placeholder="Ex.: 6,5" onChange={(e) => setText(e.target.value)} className={input} />}
      </Field>
      {tax.canEdit ? <button type="submit" disabled={saving || !dirty} className={primary}>Salvar imposto estimado</button> : null}
    </form>
  )
}
