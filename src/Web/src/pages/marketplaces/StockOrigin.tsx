import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetChannelAccountQueryKey, updateChannelAccountStockOrigin } from '@/api/generated/bemaqui'
import type { ChannelAccountDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { Dica } from '@/help/Dica'
import { originError, STOCK_ORIGIN } from './origin'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * "Origem do estoque no {canal}" (MKT-01d CA 5 e 14), na aba Parâmetros: só aparece quando o canal tem estoque por origem e a conta tem anúncio assim. Com mais de
 * uma origem do vendedor e nada escolhido, o estoque desses anúncios não sai; ao escolher, os recusados por isso voltam para a fila.
 */
export function StockOriginField({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const [value, setValue] = useState(account.stockOriginId ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [fieldError, setFieldError] = useState<string>()
  if (!account.stockOriginSupported || !account.hasStockByOrigin) return null
  const label = STOCK_ORIGIN.label(account.channelName)
  const dirty = value.trim() !== (account.stockOriginId ?? '')
  const save = async () => {
    const local = originError(value)
    setFieldError(local ?? undefined)
    if (local) return
    setBusy(true)
    setError(undefined)
    try {
      const saved = await updateChannelAccountStockOrigin(account.id, { stockOriginId: value.trim() || null, version: account.version })
      client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
      notifySuccess(value.trim() ? STOCK_ORIGIN.saved : STOCK_ORIGIN.cleared)
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setFieldError(Object.values(e.fields).flat().join(' ') || e.message)
      else if (e instanceof ApiError && e.code === 'concurrency_conflict') setError('Outra pessoa alterou esta conta. Recarregue a página e refaça a mudança.')
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <form aria-label={label} className="mt-6 max-w-xl space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); if (dirty) void save() }}>
      <h2 className="inline-flex items-center font-semibold">{label}<Dica nome={label} texto={STOCK_ORIGIN.dica(account.channelName)} /></h2>
      <FormError message={error} />
      {!account.stockOriginId ? <p className="text-sm text-muted-foreground">{STOCK_ORIGIN.empty}</p> : null}
      <Field label={STOCK_ORIGIN.field} error={fieldError} hint={STOCK_ORIGIN.hint(account.channelName)}>
        {(p) => <input {...p} value={value} inputMode="numeric" maxLength={20} disabled={!editable || busy} onChange={(e) => setValue(e.target.value)} className={input} />}
      </Field>
      {editable ? <button type="submit" disabled={busy || !dirty} className={primary}>{STOCK_ORIGIN.save}</button> : null}
    </form>
  )
}
