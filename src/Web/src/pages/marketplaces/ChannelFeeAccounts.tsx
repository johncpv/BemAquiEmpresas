import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { confirmChannelFeeAccounts, getGetChannelFeeAccountsQueryKey, saveChannelFeeAccounts, useGetChannelFeeAccounts } from '@/api/generated/bemaqui'
import type { ChannelFeeAccountsDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime } from '@/lib/format'
import {
  chooseAccount, COST_CENTER, FEE_ACCOUNTS_ERROR, FEE_ACCOUNTS_TITLE, FEE_DICAS, MARK_CONFIRMED, MOBILE_READ_ONLY, PAYOUT_DAYS, SAVE_FEE_ACCOUNTS, TO_CONFIRM_WITH_ACCOUNTANT,
} from './fees'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * "Onde lançar cada tarifa" e os parâmetros do título contra o canal (MKT-00l CA 9, 19 e 20), na aba Parâmetros da conta do canal. Editar exige
 * `marketplaces.edit` e `finance.edit` (decidido no servidor: `canEdit`); no celular, só leitura. A conta sugerida aparece ao lado, mas só vale depois de salva.
 */
export function ChannelFeeAccounts({ accountId, editable }: { accountId: string; editable: boolean }) {
  const query = useGetChannelFeeAccounts(accountId)
  const mobile = useMediaQuery(MOBILE)
  if (query.isPending) return <div className="mt-6 max-w-xl space-y-2" aria-busy="true" aria-label={FEE_ACCOUNTS_TITLE}><Skeleton className="h-8" /><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) return <ErrorState className="mt-6" title={FEE_ACCOUNTS_ERROR} message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
  return <FeeAccountsForm key={JSON.stringify(query.data.rows.map((r) => [r.ledgerAccountId, r.confirmed]))} data={query.data} editable={editable && query.data.canEdit && !mobile} mobile={mobile} />
}

export function FeeAccountsForm({ data, editable, mobile }: { data: ChannelFeeAccountsDto; editable: boolean; mobile: boolean }) {
  const client = useQueryClient()
  const [choices, setChoices] = useState<Record<string, string>>(() => Object.fromEntries(data.rows.map((r) => [r.kind, r.ledgerAccountId ?? ''])))
  const [days, setDays] = useState(data.payoutDaysAfterDelivery == null ? '' : String(data.payoutDaysAfterDelivery))
  const [center, setCenter] = useState(data.costCenterId ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const dirty = data.rows.some((r) => (choices[r.kind] ?? '') !== (r.ledgerAccountId ?? ''))
    || days !== (data.payoutDaysAfterDelivery == null ? '' : String(data.payoutDaysAfterDelivery)) || center !== (data.costCenterId ?? '')
  const complete = data.rows.every((r) => !!r.ledgerAccountId)

  const run = async (action: () => Promise<ChannelFeeAccountsDto>, message: string) => {
    setBusy(true)
    setError(undefined)
    try {
      const saved = await action()
      client.setQueryData(getGetChannelFeeAccountsQueryKey(data.accountId), saved)
      notifySuccess(message)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const save = () => run(() => saveChannelFeeAccounts(data.accountId, {
    rows: data.rows.map((r) => ({ kind: r.kind, ledgerAccountId: choices[r.kind] || null })),
    payoutDaysAfterDelivery: days.trim() === '' ? null : Number(days),
    costCenterId: center || null,
  }), 'Onde lançar cada tarifa salvo')
  const confirm = () => run(() => confirmChannelFeeAccounts(data.accountId), 'Confirmado')

  return (
    <form className="mt-6 max-w-xl space-y-3" aria-label={FEE_ACCOUNTS_TITLE} onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="font-semibold">{FEE_ACCOUNTS_TITLE}</h2>
        {data.allConfirmed ? <StatusChip tone="ok">Confirmado</StatusChip> : (
          <span className="inline-flex items-center"><StatusChip tone="warn">{TO_CONFIRM_WITH_ACCOUNTANT}</StatusChip><Dica nome={TO_CONFIRM_WITH_ACCOUNTANT} texto={FEE_DICAS.contadora} /></span>
        )}
      </div>
      {mobile && data.canEdit ? <p className="text-sm text-muted-foreground">{MOBILE_READ_ONLY}</p> : null}
      <FormError message={error} />
      <ul className="space-y-2">
        {data.rows.map((r) => {
          const chosen = choices[r.kind] ?? ''
          const missing = !chosen
          return (
            <li key={r.kind} className={`rounded-md border bg-card p-2 text-sm ${missing ? 'border-warn' : 'border-border'}`}>
              <Field label={r.label} hint={missing ? chooseAccount(r.label) : r.confirmed && r.confirmedAt ? `Confirmado em ${formatDateTime(r.confirmedAt)}` : undefined}>
                {(p) => editable ? (
                  <select {...p} value={chosen} onChange={(e) => setChoices((c) => ({ ...c, [r.kind]: e.target.value }))} className={input}>
                    <option value="">{r.suggestedAccountName ? `Sugerida: ${r.suggestedAccountName}` : 'Escolha a conta'}</option>
                    {data.options.map((o) => <option key={o.id} value={o.id}>{o.code} {o.name}</option>)}
                  </select>
                ) : <span {...p} className="block font-semibold">{r.ledgerAccountName ?? (r.suggestedAccountName ? `Sugerida: ${r.suggestedAccountName}` : '—')}</span>}
              </Field>
              {editable && missing && r.suggestedAccountId ? (
                <button type="button" className="text-xs font-semibold text-primary" onClick={() => setChoices((c) => ({ ...c, [r.kind]: r.suggestedAccountId! }))}>Usar a sugerida</button>
              ) : null}
            </li>
          )
        })}
      </ul>
      <Field label={PAYOUT_DAYS} hint="Usado quando o canal não informa a data do repasse. Vazio: a data fica a confirmar.">
        {(p) => <input {...p} type="number" inputMode="numeric" min={0} max={120} value={days} disabled={!editable} onChange={(e) => setDays(e.target.value)} className={input} />}
      </Field>
      <Field label={COST_CENTER}>
        {(p) => editable ? (
          <select {...p} value={center} onChange={(e) => setCenter(e.target.value)} className={input}>
            <option value="">Sem centro de custo</option>
            {data.costCenters.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        ) : <span {...p} className="block font-semibold">{data.costCenterName ?? 'Sem centro de custo'}</span>}
      </Field>
      {editable ? (
        <div className="flex flex-wrap gap-2">
          <button type="submit" disabled={busy || !dirty} className={primary}>{SAVE_FEE_ACCOUNTS}</button>
          {!data.allConfirmed ? <button type="button" disabled={busy || dirty || !complete} onClick={() => void confirm()} className={secondary}>{MARK_CONFIRMED}</button> : null}
        </div>
      ) : null}
    </form>
  )
}
