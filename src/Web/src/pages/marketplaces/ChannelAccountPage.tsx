import { useQueryClient } from '@tanstack/react-query'
import { Link, useParams } from '@tanstack/react-router'
import { useState } from 'react'
import {
  disconnectChannelAccount, getGetChannelAccountQueryKey, getListChannelAccountsQueryKey, pauseChannelAccount, reauthorizeChannelAccount, resumeChannelAccount,
  setChannelAccountImportOrders, updateChannelAccountEmailNotices, updateChannelAccountParameters,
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
import { ChannelAccountNotices } from './ChannelAccountNotices'
import { ChannelAutoInvoice } from './ChannelAutoInvoice'
import { ChannelEstimatedTax } from './ChannelEstimatedTax'
import { ChannelPayoutSettings } from './ChannelPayoutSettings'
import { ChannelFeeAccounts } from './ChannelFeeAccounts'
import { ChannelInvoiceParameters } from './ChannelInvoiceParameters'
import { ListingsView } from './ChannelListingsPage'
import { NO_FILTERS } from './listings'
import {
  accessEnding, accountTitle, CHANNEL_DICAS, channelUnavailable, DISCONNECT_EFFECT, NOT_RELEASED_REASON, OTHER_ENVIRONMENT, PAUSE_EFFECT, RESUME_EFFECT,
} from './channels'
import { navigation, returnProblem } from './connect'
import { EMAIL_NOTICES } from './health'
import { IMPORT_ORDERS, NEXT_STEP, ORDER_DICAS, TURN_ON_EFFECT } from './orders'
import { PriceBreaker, PublishPriceSwitch } from './PublishedPrice'
import { PublishStockSwitch, StockParameters } from './PublishedStock'
import { StockBreaker } from './StockBreaker'
import { StockOriginField } from './StockOrigin'
import { STOCK, SWITCH_LINES } from './stock'

const input = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-70 aria-[invalid=true]:border-crit'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Canais de venda → conta (MKT-00a CA 19): cabeçalho com o nome, a situação e o vendedor; "Pausar" ou "Retomar" com a confirmação que diz o efeito;
 * abas Parâmetros, Anúncios (MKT-00e1), Avisos (MKT-00c2) e Histórico. Sem `marketplaces.edit`, ou com o canal não liberado, tudo fica em leitura.
 */
export function ChannelAccountPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetChannelAccount(id)
  const canEdit = useCan('marketplaces.edit')
  const canReauthorize = useCan('marketplaces.create')
  const canDisconnect = useCan('marketplaces.delete')
  if (query.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-10 w-2/3" /><Skeleton className="h-64" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Conta não encontrada.' : 'Não foi possível carregar a conta.'}
      message={notFound ? 'Ela pode não existir mais. Volte à lista de contas.' : 'Tente de novo; se continuar, veja a Saúde da integração.'}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }
  const account = query.data
  const editable = canEdit && account.channelReleased && account.status !== 'Disconnected'
  const reauthorizable = canReauthorize && account.channelReleased && !account.channelUnavailable
    && (account.status === 'AccessExpired' || account.status === 'Connected' || !!account.pausedByEnvironment)
  const needsReauthorize = account.status === 'AccessExpired' || !!account.pausedByEnvironment
  const ending = account.status === 'Connected' && account.accessEndsInDays != null ? account.accessEndsInDays : null
  const actions = (
    <span className="flex flex-wrap gap-2">
      {reauthorizable ? <Reauthorize account={account} prominent={needsReauthorize} /> : null}
      {editable && !account.pausedByEnvironment ? <PauseResume account={account} /> : null}
      {canDisconnect && account.status !== 'Disconnected' ? <Disconnect account={account} /> : null}
    </span>
  )
  return (
    <>
      <PageHeading title={accountTitle(account)}
        description={<span className="inline-flex items-center">Conta do canal<Dica nome="Conta do canal" texto={CHANNEL_DICAS.conta} /></span>}
        meta={<AccountMeta account={account} />}
        actions={actions} />
      {account.channelUnavailable ? <p role="status" className="mb-4 rounded-md border border-border bg-card p-3 text-sm">{channelUnavailable(account.channelName)}</p> : null}
      {account.pausedByEnvironment ? <p role="status" className="mb-4 rounded-md border border-warn bg-card p-3 text-sm">{OTHER_ENVIRONMENT}</p> : null}
      {ending != null && !account.channelUnavailable ? (
        <div role="status" className="mb-4 flex flex-wrap items-center gap-3 rounded-md border border-warn bg-card p-3 text-sm">
          <span>{accessEnding(ending)}</span>
          {reauthorizable ? <Reauthorize account={account} prominent /> : null}
        </div>
      ) : null}
      <UrlTabs label="Seções da conta" fallback="parametros" tabs={[
        { id: 'parametros', label: 'Parâmetros', keepMounted: true, content: <><Parameters key={`p${account.version}`} account={account} editable={editable} /><StockParameters key={`s${account.version}`} account={account} editable={editable} /><StockOriginField key={`o${account.version}`} account={account} editable={editable} /><StockBreaker accountId={account.id} /><PriceBreaker accountId={account.id} /><EmailNotices key={`e${account.version}`} account={account} editable={editable} /><ChannelFeeAccounts accountId={account.id} editable={editable} /><ChannelEstimatedTax accountId={account.id} /><ChannelPayoutSettings accountId={account.id} /><ChannelInvoiceParameters accountId={account.id} editable={editable} /><ChannelAutoInvoice accountId={account.id} /></> },
        { id: 'anuncios', label: 'Anúncios', content: <AccountListings accountId={account.id} /> },
        { id: 'avisos', label: 'Avisos', content: <ChannelAccountNotices accountId={account.id} /> },
        { id: 'historico', label: 'Histórico', content: <RecordHistory entity="ChannelAccount" id={account.id} /> },
      ]} />
    </>
  )
}

/** Aba Anúncios da conta (MKT-00e1): a mesma lista da tela de Anúncios, com os filtros guardados só na aba. */
function AccountListings({ accountId }: { accountId: string }) {
  const [filters, setFilters] = useState(NO_FILTERS)
  return <ListingsView accountId={accountId} filters={filters} onFilters={setFilters} />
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

/**
 * "Reautorizar" (MKT-00b2 CA 15 a 17): leva ao canal com o 2FA no ato e volta pela mesma tela de retorno. A mesma conta volta a "Conectada"; outra conta é
 * recusada sem mudar nada.
 */
function Reauthorize({ account, prominent }: { account: ChannelAccountDetail; prominent: boolean }) {
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const go = async () => {
    setBusy(true)
    setProblem(null)
    try {
      const started = await reauthorizeChannelAccount(account.id)
      const url = new URL(started.authorizationUrl)
      if (url.protocol !== 'https:') throw new Error('url')
      navigation.assign(url.toString())
    } catch (e) {
      setProblem(returnProblem(e).message)
      setBusy(false)
    }
  }
  return (
    <span className="inline-flex flex-col gap-1">
      <button type="button" className={prominent ? primary : secondary} disabled={busy} onClick={() => void go()}>
        {busy ? 'Indo ao canal…' : 'Reautorizar'}
      </button>
      {problem ? <span role="alert" className="text-xs text-crit">{problem}</span> : null}
    </span>
  )
}

/** "Desconectar" (CA 18): confirmação em tela cheia a 400 px, com o efeito e o nome da conta digitado. */
function Disconnect({ account }: { account: ChannelAccountDetail }) {
  const client = useQueryClient()
  return (
    <ConfirmDialog verb="Desconectar" done="Conta desconectada" title="Desconectar a conta" size="lg"
      description={DISCONNECT_EFFECT}
      typed={{ word: account.name, label: `Para confirmar, digite o nome da conta: ${account.name}` }}
      trigger={<button type="button" className={secondary}>Desconectar</button>}
      onConfirm={async () => {
        await disconnectChannelAccount(account.id, { name: account.name })
        await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(account.id) })
        await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
      }} />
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

/** Aba Parâmetros (CA 15): apelido no ERP, loja e local de estoque; o local principal já vem sugerido. As três chaves, nesta ordem: "Importar pedidos", "Enviar estoque" e "Enviar preço" (MKT-00g1 CA 8). */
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
      {account.publishStockEnabled || account.publishStockAwaitingApproval ? <p className="text-sm text-muted-foreground">{STOCK.location}: <b>{account.stockLocationName ?? "Sem local"}</b>. Com "Enviar estoque" ligada, mude o local no bloco {STOCK.published}, com a prévia.</p> : (
      <Field label="Local de estoque" error={problem.stocklocationid}>
        {(p) => (
          <select {...p} value={locationId} disabled={!editable} onChange={(e) => setLocationChoice(e.target.value)} className={input}>
            <option value="">{editable ? 'Sem local' : (account.stockLocationName ?? 'Sem local')}</option>
            {locations.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        )}
      </Field>)}
      <dl className="grid gap-2 rounded-md border border-border bg-card p-3 text-sm sm:grid-cols-3">
        <ImportOrdersSwitch account={account} editable={editable} />
        <PublishStockSwitch account={account} editable={editable} />
        <PublishPriceSwitch account={account} editable={editable} />
      </dl>
      {editable ? (
        <FormActions dirty={dirty}>
          <button type="submit" disabled={saving || !dirty} className={primary}>Salvar parâmetros</button>
        </FormActions>
      ) : null}
    </form>
  )
}

/**
 * "Importar pedidos" (MKT-00j1 CA 2 e 20): nasce desligada; ligar e desligar exige `marketplaces.edit` e é auditado no servidor. Ligada, o próximo passo é
 * "Ver os pedidos do canal". Desligar com "Enviar estoque" ligada confirma antes: as duas desligam na mesma gravação (MKT-00g1 CA 10).
 */
export function ImportOrdersSwitch({ account, editable }: { account: ChannelAccountDetail; editable: boolean }) {
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const on = account.importOrdersEnabled
  const stockOn = account.publishStockEnabled || !!account.publishStockAwaitingApproval
  const toggle = async () => {
    setBusy(true)
    setError(undefined)
    try {
      const saved = await setChannelAccountImportOrders(account.id, { enabled: !on, version: account.version })
      client.setQueryData(getGetChannelAccountQueryKey(account.id), saved)
      await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
      notifySuccess(on ? 'Importação de pedidos desligada' : 'Importação de pedidos ligada')
    } catch (e) {
      setError(e instanceof ApiError && e.code === 'concurrency_conflict'
        ? 'Outra pessoa alterou esta conta. Recarregue a página e refaça a mudança.'
        : e instanceof ApiError ? e.message : 'Não foi possível mudar a importação. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="space-y-1">
      <dt className="inline-flex items-center text-xs text-muted-foreground">{IMPORT_ORDERS}<Dica nome={IMPORT_ORDERS} texto={ORDER_DICAS.importar} /></dt>
      <dd className="flex flex-wrap items-center gap-2">
        {editable && account.status !== 'Disconnected' && on && stockOn ? (
          <ConfirmDialog verb="Desligar" done="Importação de pedidos desligada" title="Desligar a importação de pedidos" description={STOCK.alsoTurnsOffStock}
            trigger={<button type="button" role="switch" aria-checked={on} aria-label={IMPORT_ORDERS} className={secondary}>Ligado</button>}
            onConfirm={toggle} />
        ) : editable && account.status !== 'Disconnected' ? (
          <button type="button" role="switch" aria-checked={on} aria-label={IMPORT_ORDERS} disabled={busy} onClick={() => void toggle()}
            className="inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60">
            {on ? 'Ligado' : 'Desligado'}
          </button>
        ) : <span className="font-semibold">{on ? 'Ligado' : 'Desligado'}</span>}
      </dd>
      <p className="text-xs text-muted-foreground">{SWITCH_LINES.importOrders}</p>
      {on ? (
        <p className="text-xs">
          <span className="block text-muted-foreground">{TURN_ON_EFFECT}</span>
          <Link to="/app/canais/pedidos" search={{ conta: account.id } as never} className="font-semibold text-primary">{NEXT_STEP}</Link>
        </p>
      ) : null}
      {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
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
