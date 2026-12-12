import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetChannelAccountQueryKey, getGetChannelInvoiceParametersQueryKey, saveChannelInvoiceParameters, useGetChannelInvoiceParameters } from '@/api/generated/bemaqui'
import type { ChannelInvoiceParameters as Params } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { cnpjDigits, INVOICE_DICAS, INVOICE_FROM } from './invoices'

const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const TITLE = 'Nota fiscal dos pedidos'

/**
 * "Emitir a nota a partir de" e o CNPJ do intermediador da conta do canal (MKT-00p CA 4 e NT 2020.006). Salvar exige `marketplaces.edit` (o servidor confere e
 * audita); a identificação do vendedor no canal vai sozinha e só aparece para conferência.
 */
export function ChannelInvoiceParameters({ accountId, editable }: { accountId: string; editable: boolean }) {
  const query = useGetChannelInvoiceParameters(accountId)
  if (query.isPending) return <div className="mt-6 max-w-xl" aria-busy="true" aria-label={TITLE}><Skeleton className="h-24" /></div>
  if (query.isError || !query.data) return <ErrorState className="mt-6" title="Não foi possível carregar a nota fiscal dos pedidos." message="O resto da conta continua funcionando." onRetry={() => void query.refetch()} />
  return <InvoiceParametersForm key={query.data.version} accountId={accountId} params={query.data} editable={editable} />
}

export function InvoiceParametersForm({ accountId, params, editable }: { accountId: string; params: Params; editable: boolean }) {
  const client = useQueryClient()
  const [from, setFrom] = useState(params.invoiceFrom)
  const [cnpj, setCnpj] = useState(params.intermediaryCnpj ?? '')
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<string>()
  const [error, setError] = useState<string>()
  const dirty = from !== params.invoiceFrom || cnpjDigits(cnpj) !== (params.intermediaryCnpj ?? '')
  const save = async () => {
    setProblem(undefined)
    setError(undefined)
    const digits = cnpjDigits(cnpj)
    if (digits && digits.length !== 14) {
      setProblem('Informe os 14 dígitos do CNPJ.')
      return
    }
    setSaving(true)
    try {
      await saveChannelInvoiceParameters(accountId, { invoiceFrom: from, intermediaryCnpj: digits || null, version: params.version })
      await client.invalidateQueries({ queryKey: getGetChannelInvoiceParametersQueryKey(accountId) })
      await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(accountId) })
      notifySuccess('Nota fiscal dos pedidos salva')
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setProblem(Object.values(e.fields).flat().join(' ') || e.message)
      else if (e instanceof ApiError && e.code === 'concurrency_conflict') setError('Outra pessoa alterou esta conta. Recarregue a página para ver os dados atuais e refaça a mudança.')
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="mt-6 max-w-xl space-y-3" aria-label={TITLE} onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <h2 className="font-semibold">{TITLE}</h2>
      <FormError message={error} />
      <Field label="Emitir a nota a partir de" dica={INVOICE_DICAS.apartir}>
        {(p) => (
          <select {...p} value={from} disabled={!editable} onChange={(e) => setFrom(e.target.value)} className={input}>
            {INVOICE_FROM.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
          </select>
        )}
      </Field>
      <Field label="CNPJ do intermediador" dica={INVOICE_DICAS.intermediador} error={problem}
        hint={`Identificação da conta no canal, que vai junto: ${params.sellerId}. Sem o CNPJ, a nota do pedido do canal não sai por aqui.${params.canEditIntermediary ? '' : ' Mudar o CNPJ exige também poder editar o Fiscal.'}`}>
        {(p) => <input {...p} inputMode="numeric" autoComplete="off" value={cnpj} disabled={!editable || !params.canEditIntermediary} placeholder="00.000.000/0000-00" onChange={(e) => setCnpj(e.target.value)} className={input} />}
      </Field>
      {editable ? <button type="submit" disabled={saving || !dirty} className={primary}>Salvar nota fiscal dos pedidos</button> : null}
    </form>
  )
}
