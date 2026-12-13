import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetChannelAccountQueryKey, getGetChannelPayoutSettingsQueryKey, saveChannelPayoutSettings, useGetChannelPayoutSettings } from '@/api/generated/bemaqui'
import type { PayoutSettingsDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { formatMoney } from '@/lib/format'
import { parsePercent } from './results'
import { PAYOUT_DICAS, RECEIVING, TOLERANCE } from './payouts'

const input = 'min-h-11 rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums disabled:opacity-70 aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * "Onde o dinheiro cai" e "Tolerância por pedido" da conta do canal (MKT-00m1 CA 3 e 10). Salvar exige `marketplaces.edit` e `finance.edit` (o servidor decide
 * `canEdit`), é auditado e a tolerância nova só vale para os repasses importados depois. Sem o Financeiro, a seção explica e não oferece edição.
 */
export function ChannelPayoutSettings({ accountId }: { accountId: string }) {
  const query = useGetChannelPayoutSettings(accountId)
  if (query.isPending) return <div className="mt-6 max-w-xl" aria-busy="true" aria-label="Repasses"><Skeleton className="h-16" /></div>
  if (query.isError || !query.data) return <ErrorState className="mt-6" title="Não foi possível carregar os parâmetros do repasse." message="O resto da conta continua funcionando." onRetry={() => void query.refetch()} />
  return <PayoutSettingsForm key={query.data.version} settings={query.data} />
}

function toText(value: number): string {
  return value.toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
}

export function PayoutSettingsForm({ settings }: { settings: PayoutSettingsDto }) {
  const client = useQueryClient()
  const [receiving, setReceiving] = useState(settings.receivingAccountId ?? '')
  const [text, setText] = useState(toText(settings.tolerancePerOrder))
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<string>()
  const [error, setError] = useState<string>()
  const tolerance = parsePercent(text)
  const dirty = receiving !== (settings.receivingAccountId ?? '') || tolerance !== settings.tolerancePerOrder
  const save = async () => {
    setProblem(undefined)
    setError(undefined)
    if (tolerance == null || Number.isNaN(tolerance) || tolerance < 0 || tolerance > settings.maxTolerancePerOrder) {
      setProblem(`Informe uma tolerância de R$ 0,00 a ${formatMoney(settings.maxTolerancePerOrder)}.`)
      return
    }
    setSaving(true)
    try {
      await saveChannelPayoutSettings(settings.accountId, { receivingAccountId: receiving || null, tolerancePerOrder: tolerance, version: settings.version })
      await client.invalidateQueries({ queryKey: getGetChannelPayoutSettingsQueryKey(settings.accountId) })
      await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(settings.accountId) })
      notifySuccess('Parâmetros do repasse salvos')
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setProblem(Object.values(e.fields).flat().join(' ') || e.message)
      else if (e instanceof ApiError && e.code === 'concurrency_conflict') setError('Outra pessoa alterou esta conta. Recarregue a página para ver os dados atuais e refaça a mudança.')
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="mt-6 max-w-xl space-y-3" aria-label="Repasses" onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <h2 className="font-semibold">Repasses</h2>
      {!settings.financeReleased ? <p className="text-sm text-muted-foreground">A conferência dos repasses usa o Financeiro, que não está liberado nesta versão do sistema.</p> : null}
      <FormError message={error} />
      <Field label={RECEIVING} dica={PAYOUT_DICAS.onde}
        hint={settings.canEdit ? 'A conta financeira em que o canal deposita. Sem ela, a tela Repasses mostra só a Previsão.' : (settings.receivingAccountName ?? 'Não definida')}>
        {(p) => settings.canEdit ? (
          <select {...p} value={receiving} onChange={(e) => setReceiving(e.target.value)} className={input}>
            <option value="">Não definida</option>
            {settings.accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        ) : <input {...p} value={settings.receivingAccountName ?? 'Não definida'} disabled className={input} />}
      </Field>
      <Field label={TOLERANCE} dica={PAYOUT_DICAS.tolerancia} error={problem}
        hint={`De R$ 0,00 a ${formatMoney(settings.maxTolerancePerOrder)}. Vale para os repasses importados depois da mudança. O relatório enviado é apagado ${settings.retentionDays} dias depois da importação.`}>
        {(p) => <input {...p} inputMode="decimal" value={text} disabled={!settings.canEdit} onChange={(e) => setText(e.target.value)} className={input} />}
      </Field>
      {settings.canEdit ? <button type="submit" disabled={saving || !dirty} className={primary}>Salvar parâmetros do repasse</button> : null}
    </form>
  )
}
