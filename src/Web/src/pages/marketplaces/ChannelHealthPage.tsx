import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState, type ReactNode } from 'react'
import {
  getGetChannelHealthFailuresQueryKey, getGetChannelHealthQueueQueryKey, getGetChannelHealthSummaryQueryKey, resendSyncRequest, syncChannelAccountNow,
  useGetChannelHealthAccess, useGetChannelHealthFailures, useGetChannelHealthNotices, useGetChannelHealthQueue,
} from '@/api/generated/bemaqui'
import type { HealthAccessItem, HealthFailureItem, HealthNoticesItem, HealthQueueItem } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { HealthSummary } from './HealthSummary'
import { ACTION_DONE, ACTION_LABEL, APP_PAUSED_TEXT, failureLook, HEALTH_DICAS, HEALTH_ERROR, NOTICES_TODAY, type FailureAction } from './health'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/** Bloco da tela com título e os seus próprios estados: um erro aqui não derruba os outros (CA 5). */
function Block({ title, dica, children }: { title: string; dica?: ReactNode; children: ReactNode }) {
  return (
    <section aria-label={title} className="space-y-3 rounded-md border border-border bg-card p-4">
      <h2 className="flex items-center font-semibold">{title}{dica}</h2>
      {children}
    </section>
  )
}

function Loading() {
  return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-10" /></div>
}

/**
 * Canais de venda → Saúde da integração (MKT-00d2 CA 2 a 6): em uma linha por conta, a ligação com o canal está funcionando? Depois, três blocos que leem as tabelas
 * (a tela abre mesmo com a fila parada): Fila, Falhas, Acesso à conta e Números do dia (MKT-01b). Cada bloco busca os seus dados; o texto de cada causa é fixo aqui.
 */
export function ChannelHealthPage() {
  return (
    <>
      <PageHeading title="Saúde da integração" description="Em uma linha por conta: a ligação com o canal está funcionando? Quando não está, o que fazer." />
      <section aria-label="Resumo por conta" className="mb-4"><HealthSummary /></section>
      <div className="grid gap-4 lg:grid-cols-2">
        <QueueBlock />
        <FailuresBlock />
        <AccessBlock />
        <NoticesBlock />
      </div>
    </>
  )
}

function QueueBlock() {
  const query = useGetChannelHealthQueue()
  return (
    <Block title="Fila">
      {query.isPending ? <Loading /> : null}
      {query.isError ? <ErrorState title="Não foi possível ler a fila" message={HEALTH_ERROR} onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma conta para acompanhar.</p> : null}
      {query.data && query.data.length > 0 ? <ul className="space-y-3">{query.data.map((q) => <QueueRow key={q.accountId} item={q} />)}</ul> : null}
    </Block>
  )
}

function QueueRow({ item }: { item: HealthQueueItem }) {
  const throttled = item.throttledUntil ? new Date(item.throttledUntil).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit', timeZone: 'America/Sao_Paulo' }) : null
  return (
    <li className="space-y-0.5 text-sm">
      <p className="font-semibold">{item.channelName} — {item.name}</p>
      {item.pending === 0 ? <p className="text-muted-foreground">Nenhuma chamada esperando.</p> : (
        <p><span className="tabular-nums">{item.pending}</span> {item.pending === 1 ? 'chamada espera' : 'chamadas esperam'}
          {item.oldestAt ? <span className="text-muted-foreground">; a mais antiga desde <span className="tabular-nums">{formatDateTime(item.oldestAt)}</span></span> : null}.
        </p>
      )}
      {throttled ? <p className="text-muted-foreground">O canal limitou as chamadas; voltaremos ao ritmo normal às <span className="tabular-nums">{throttled}</span>.</p> : null}
    </li>
  )
}

function FailuresBlock() {
  const query = useGetChannelHealthFailures()
  return (
    <Block title="Falhas">
      {query.isPending ? <Loading /> : null}
      {query.isError ? <ErrorState title="Não foi possível ler as falhas" message={HEALTH_ERROR} onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.length === 0 ? <EmptyState title="Nenhuma falha." description="Se algo falhar, a causa e o que fazer aparecem aqui." /> : null}
      {query.data && query.data.length > 0 ? <ul className="space-y-3">{query.data.map((f, i) => <FailureRow key={`${f.accountId}-${f.cause}-${f.requestId ?? i}`} item={f} />)}</ul> : null}
    </Block>
  )
}

/** Uma falha: o texto fixo da causa e o próximo passo com verbo claro; sem `marketplaces.edit`, o motivo no lugar do botão (CA 6). */
function FailureRow({ item }: { item: HealthFailureItem }) {
  const look = failureLook(item.cause)
  const canEdit = useCan('marketplaces.edit')
  return (
    <li className="space-y-1 border-l-2 border-warn pl-3 text-sm">
      <p className="font-semibold">{item.channelName} — {item.name}{item.count > 1 ? <span className="ml-2 font-normal text-muted-foreground tabular-nums">({item.count}×)</span> : null}</p>
      <p>{look.text}</p>
      {item.lastAt ? <p className="text-xs text-muted-foreground tabular-nums">{formatDateTime(item.lastAt)}</p> : null}
      {look.action !== 'none' ? <FailureButton action={look.action} item={item} canEdit={canEdit} /> : null}
    </li>
  )
}

function FailureButton({ action, item, canEdit }: { action: Exclude<FailureAction, 'none'>; item: HealthFailureItem; canEdit: boolean }) {
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  if (action === 'view-recovered') {
    // Só leitura: abre a aba Avisos da conta, onde os avisos recuperados aparecem com o assunto e o número (MKT-01b CA 13).
    return <Link to="/app/canais/contas/$id" params={{ id: item.accountId }} search={{ aba: 'avisos' }} className={secondary}>{ACTION_LABEL[action]}</Link>
  }
  if (!canEdit) return <p className="text-xs text-muted-foreground">Peça a quem edita os canais de venda para fazer isto.</p>
  if (action === 'reauthorize') {
    return <Link to="/app/canais/contas/$id" params={{ id: item.accountId }} className={secondary}>{ACTION_LABEL[action]}</Link>
  }
  const run = async () => {
    setBusy(true)
    try {
      if (action === 'resend' && item.requestId) await resendSyncRequest(item.requestId)
      else await syncChannelAccountNow(item.accountId)
      notifySuccess(ACTION_DONE[action])
      await Promise.all([
        client.invalidateQueries({ queryKey: getGetChannelHealthFailuresQueryKey() }),
        client.invalidateQueries({ queryKey: getGetChannelHealthQueueQueryKey() }),
        client.invalidateQueries({ queryKey: getGetChannelHealthSummaryQueryKey() }),
      ])
    } catch (e) {
      notifyError(e instanceof ApiError && e.status === 429 ? 'Muitas tentativas seguidas. Espere um instante e tente de novo.' : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return <button type="button" className={secondary} disabled={busy} onClick={() => void run()}>{ACTION_LABEL[action]}</button>
}

function AccessBlock() {
  const query = useGetChannelHealthAccess()
  return (
    <Block title="Acesso à conta" dica={<Dica nome="Acesso à conta" texto={HEALTH_DICAS.acesso} />}>
      {query.isPending ? <Loading /> : null}
      {query.isError ? <ErrorState title="Não foi possível ler o acesso das contas" message={HEALTH_ERROR} onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma conta para acompanhar.</p> : null}
      {query.data && query.data.length > 0 ? <ul className="space-y-3">{query.data.map((a) => <AccessRow key={a.accountId} item={a} />)}</ul> : null}
    </Block>
  )
}

function AccessRow({ item }: { item: HealthAccessItem }) {
  const canEdit = useCan('marketplaces.edit')
  let text: string
  if (!item.channelReleased) text = `O ${item.channelName} ainda não foi liberado para a sua empresa.`
  else if (item.status === 'AccessExpired') text = 'Acesso vencido.'
  else if (item.daysLeft != null && item.daysLeft < 7) text = item.daysLeft === 0 ? 'O acesso à conta vence hoje.' : `O acesso à conta vence em ${item.daysLeft} ${item.daysLeft === 1 ? 'dia' : 'dias'}.`
  else text = 'Acesso em dia.'
  return (
    <li className="space-y-1 text-sm">
      <p className="font-semibold">{item.channelName} — {item.name}</p>
      <p>{text}</p>
      {item.channelReleased && item.appPaused ? <p className="text-muted-foreground">{APP_PAUSED_TEXT(item.channelName)}</p> : null}
      {item.channelReleased && item.status === 'AccessExpired' && canEdit
        ? <Link to="/app/canais/contas/$id" params={{ id: item.accountId }} className={secondary}>Reautorizar</Link> : null}
    </li>
  )
}

/** Números do dia (MKT-01b CA 13): por conta, os avisos do canal recebidos hoje e os recuperados pela conferência. A 400 px, os dois números ficam em uma coluna. */
function NoticesBlock() {
  const query = useGetChannelHealthNotices()
  const total = query.data?.reduce((sum, n) => sum + n.received, 0) ?? 0
  return (
    <Block title={NOTICES_TODAY.title} dica={<Dica nome="Aviso do canal" texto={HEALTH_DICAS.avisos} />}>
      {query.isPending ? <Loading /> : null}
      {query.isError ? <ErrorState title={NOTICES_TODAY.error} message={HEALTH_ERROR} onRetry={() => void query.refetch()} /> : null}
      {query.data && total === 0 ? <EmptyState title={NOTICES_TODAY.empty} description={NOTICES_TODAY.emptyHint} /> : null}
      {query.data && total > 0 ? <ul className="space-y-3">{query.data.map((n) => <NoticesRow key={n.accountId} item={n} />)}</ul> : null}
    </Block>
  )
}

function NoticesRow({ item }: { item: HealthNoticesItem }) {
  return (
    <li className="space-y-1 text-sm">
      <p className="font-semibold">{item.channelName} — {item.name}</p>
      <dl className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        <div><dt className="text-muted-foreground">{NOTICES_TODAY.received}</dt><dd className="text-lg font-semibold tabular-nums">{item.received}</dd></div>
        <div><dt className="text-muted-foreground">{NOTICES_TODAY.recovered}</dt><dd className="text-lg font-semibold tabular-nums">{item.recovered}</dd></div>
      </dl>
    </li>
  )
}
