import { useQueryClient } from '@tanstack/react-query'
import { useParams } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getGetChannelAccountQueryKey, getListChannelAccountsQueryKey, pauseChannelAccount, resumeChannelAccount, updateChannelAccountEmailNotices, updateChannelAccountParameters,
  useChannelAccountOptions, useGetChannelAccount,
} from '@/api/generated/bemaqui'
import type { ChannelAccountDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormActions, FormError } from '@/components/form/form'
import { RecordHistory } from '@/components/history/RecordHistory'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { UrlTabs } from '@/components/ui/url-tabs'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { AccountStatusChip } from './AccountStatusChip'
import { accountTitle, CHANNEL_DICAS, NOT_RELEASED_REASON, PAUSE_EFFECT, RESUME_EFFECT } from './channels'
import { EMAIL_NOTICES } from './health'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Canais de venda → conta (MKT-00a CA 19): cabeçalho com o nome, a situação e o vendedor; "Pausar" ou "Retomar" com a confirmação que diz o efeito;
 * abas Parâmetros e Histórico. Sem `marketplaces.edit`, ou com o canal não liberado, tudo fica em leitura.
 */
export function ChannelAccountPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetChannelAccount(id)
  const canEdit = useCan('marketplaces.edit')
  if (query.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-10 w-2/3" /><Skeleton className="h-64" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Conta não encontrada.' : 'Não foi possível carregar a conta.'}
      message={notFound ? 'Ela pode não existir mais. Volte à lista de contas.' : 'Tente de novo; se continuar, veja a Saúde da integração.'}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }
  const account = query.data
  const editable = canEdit && account.channelReleased && account.status !== 'Disconnected'
  return (
    <>
      <PageHeading title={accountTitle(account)}
        description={<span className="inline-flex items-center">Conta do canal<Dica nome="Conta do canal" texto={CHANNEL_DICAS.conta} /></span>}
        meta={<AccountMeta account={account} />}
        actions={editable ? <PauseResume account={account} /> : undefined} />
      <UrlTabs label="Seções da conta" fallback="parametros" tabs={[
        { id: 'parametros', label: 'Parâmetros', keepMounted: true, content: <><Parameters key={`p${account.version}`} account={account} editable={editable} /><EmailNotices key={`e${account.version}`} account={account} editable={editable} /></> },
        { id: 'historico', label: 'Histórico', content: <RecordHistory entity="ChannelAccount" id={account.id} /> },
      ]} />
    </>
  )
}

function AccountMeta({ account }: { account: ChannelAccountDetail }) {
  return (
    <span className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
      <AccountStatusChip account={account} />
      {account.status === 'AccessExpired' && account.channelReleased ? <Dica nome="Acesso vencido" texto={CHANNEL_DICAS.acessoVencido} /> : null}
      <span className="text-muted-foreground">Vendedor <span className="tabular-nums">{account.sellerId}</span></span>
      <span className="text-muted-foreground">Conectada em <span className="tabular-nums">{formatDateTime(account.connectedAt)}</span></span>
      {!account.channelReleased ? <span className="text-muted-foreground">{NOT_RELEASED_REASON}</span> : null}
    </span>
  )
}

/** "Pausar" e "Retomar" (CA 16): a confirmação repete o verbo e diz o efeito; a versão lida pela tela segue na chamada. */
function PauseResume({ account }: { account: ChannelAccountDetail }) {
  const client = useQueryClient()
  const [open, setOpen] = useState(false)
  if (account.status !== 'Connected' && account.status !== 'Paused') return null
  const pausing = account.status === 'Connected'
  const refresh = async (saved: ChannelAccountDetail) => {
    client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
    await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
  }
  return (
    <ConfirmDialog open={open} onOpenChange={setOpen} verb={pausing ? 'Pausar' : 'Retomar'} done={pausing ? 'Conta pausada' : 'Conta retomada'}
      title={pausing ? 'Pausar a conta' : 'Retomar a conta'} description={pausing ? PAUSE_EFFECT : RESUME_EFFECT}
      trigger={<button type="button" className={secondary}>{pausing ? 'Pausar' : 'Retomar'}</button>}
      onReload={() => client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(account.id) })}
      onConfirm={async () => refresh(pausing ? await pauseChannelAccount(account.id, { version: account.version }) : await resumeChannelAccount(account.id, { version: account.version }))} />
  )
}

/** Aba Parâmetros (CA 15): apelido no ERP, loja e local de estoque; o local principal já vem sugerido. As três chaves ficam só em leitura. */
function Parameters({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const options = useChannelAccountOptions({ query: { enabled: editable } })
  const [label, setLabel] = useState(account.label ?? '')
  const [storeId, setStoreId] = useState(account.storeId ?? '')
  const [locationChoice, setLocationChoice] = useState<string | null>(account.stockLocationId ?? null)
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<Record<string, string>>({})
  const [error, setError] = useState<string>()
  // Propositivo: sem local gravado, o formulário já vem com o principal.
  const locationId = locationChoice ?? options.data?.suggestedStockLocationId ?? ''
  const dirty = label !== (account.label ?? '') || storeId !== (account.storeId ?? '') || locationId !== (account.stockLocationId ?? '')

  const save = async () => {
    setSaving(true)
    setProblem({})
    setError(undefined)
    try {
      const saved = await updateChannelAccountParameters(account.id, { label: label.trim() || null, storeId: storeId || null, stockLocationId: locationId || null, version: account.version })
      client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
      await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
      notifySuccess('Parâmetros salvos')
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) {
        const next: Record<string, string> = {}
        for (const [path, messages] of Object.entries(e.fields)) next[path.toLowerCase()] = messages.join(' ')
        setProblem(next)
        setError('Confira os campos marcados.')
      } else if (e instanceof ApiError && e.code === 'concurrency_conflict') {
        setError('Outra pessoa alterou esta conta. Recarregue a página para ver os dados atuais e refaça a mudança.')
      } else {
        setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
      }
    } finally {
      setSaving(false)
    }
  }

  if (editable && options.isError) return <ErrorState title="Não foi possível carregar as opções." message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void options.refetch()} />
  const stores = options.data?.stores ?? []
  const locations = options.data?.stockLocations ?? []
  return (
    <form className="max-w-xl space-y-4" onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <FormError message={error} />
      <Field label="Apelido no sistema" hint="Como a conta aparece nas telas. Vazio usa o nome que vem do canal.">
        {(p) => <input {...p} value={label} maxLength={80} disabled={!editable} placeholder={account.nickname} onChange={(e) => setLabel(e.target.value)} className={input} />}
      </Field>
      <Field label="Loja" error={problem.storeid}>
        {(p) => (
          <select {...p} value={storeId} disabled={!editable} onChange={(e) => setStoreId(e.target.value)} className={input}>
            <option value="">{editable ? 'Sem loja' : (account.storeName ?? 'Sem loja')}</option>
            {stores.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        )}
      </Field>
      <Field label="Local de estoque" error={problem.stocklocationid}>
        {(p) => (
          <select {...p} value={locationId} disabled={!editable} onChange={(e) => setLocationChoice(e.target.value)} className={input}>
            <option value="">{editable ? 'Sem local' : (account.stockLocationName ?? 'Sem local')}</option>
            {locations.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        )}
      </Field>
      <dl className="grid gap-2 rounded-md border border-border bg-card p-3 text-sm sm:grid-cols-3">
        <Switch name="Receber pedidos" on={account.importOrdersEnabled} />
        <Switch name="Atualizar estoque" on={account.publishStockEnabled} />
        <Switch name="Atualizar preço" on={account.publishPriceEnabled} />
      </dl>
      {editable ? (
        <FormActions dirty={dirty}>
          <button type="submit" disabled={saving || !dirty} className={primary}>Salvar parâmetros</button>
        </FormActions>
      ) : null}
    </form>
  )
}

function Switch({ name, on }: { name: string; on: boolean }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{name}</dt>
      <dd className="font-semibold">{on ? 'Ligado' : 'Desligado'}</dd>
    </div>
  )
}

/**
 * "Avisos por e-mail" (MKT-00d2 CA 11): os dois tipos de evento urgente nascem ligados e cada um pode ser desligado; a mudança é auditada. O sino não depende destas
 * chaves. Sem `marketplaces.edit`, ou com o canal não liberado, só leitura.
 */
function EmailNotices({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const [sold, setSold] = useState(account.emailSoldWithoutStock)
  const [deadline, setDeadline] = useState(account.emailShippingDeadline)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string>()
  const dirty = sold !== account.emailSoldWithoutStock || deadline !== account.emailShippingDeadline
  const save = async () => {
    setSaving(true)
    setError(undefined)
    try {
      const saved = await updateChannelAccountEmailNotices(account.id, { soldWithoutStock: sold, shippingDeadline: deadline, version: account.version })
      client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
      notifySuccess('Avisos por e-mail salvos')
    } catch (e) {
      setError(e instanceof ApiError && e.code === 'concurrency_conflict'
        ? 'Outra pessoa alterou esta conta. Recarregue a página para ver os dados atuais e refaça a mudança.'
        : e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="mt-6 max-w-xl space-y-3" aria-label={EMAIL_NOTICES.title} onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
      <h2 className="font-semibold">{EMAIL_NOTICES.title}</h2>
      <p className="text-sm text-muted-foreground">{EMAIL_NOTICES.intro}</p>
      <FormError message={error} />
      <label className="flex items-start gap-3 text-sm">
        <input type="checkbox" className="mt-1 size-5" checked={sold} disabled={!editable} onChange={(e) => setSold(e.target.checked)} />
        <span><span className="font-semibold">{EMAIL_NOTICES.soldWithoutStock}</span><br /><span className="text-muted-foreground">{EMAIL_NOTICES.soldWithoutStockHint}</span></span>
      </label>
      <label className="flex items-start gap-3 text-sm">
        <input type="checkbox" className="mt-1 size-5" checked={deadline} disabled={!editable} onChange={(e) => setDeadline(e.target.checked)} />
        <span><span className="font-semibold">{EMAIL_NOTICES.shippingDeadline}</span><br /><span className="text-muted-foreground">{EMAIL_NOTICES.shippingDeadlineHint}</span></span>
      </label>
      {editable ? <button type="submit" disabled={saving || !dirty} className={primary}>Salvar avisos</button> : null}
    </form>
  )
}
