import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getListChannelAccountNoticesQueryKey, reprocessChannelAccountNotice, useListChannelAccountNotices } from '@/api/generated/bemaqui'
import type { ChannelNoticeItem, ChannelNoticesPageDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import {
  IGNORED_DICA, NOTICE_DICA, NOTICES_EMPTY, NOTICES_ERROR, NOTICES_ERROR_HINT, NOTICES_INTRO, NOTICES_PAGE_SIZE, noticeLook, noticeSubject, REPROCESS, REPROCESSED,
} from './notices'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * Aba Avisos da conta (MKT-00c2 CA 20 e 21): os avisos do canal desta conta, com o assunto, o número no canal, quando chegou e a situação; sem corpo (não há
 * corpo guardado). "Processar de novo" só no aviso parado e só com `marketplaces.edit`. A 400 px as linhas viram cartões.
 */
export function ChannelAccountNotices({ accountId }: { accountId: string }) {
  const [page, setPage] = useState(1)
  const query = useListChannelAccountNotices(accountId, { page, pageSize: NOTICES_PAGE_SIZE })
  if (query.isPending) {
    return <div className="space-y-2" aria-busy="true" aria-label="Carregando os avisos">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-12" />)}</div>
  }
  if (query.isError || !query.data) return <ErrorState title={NOTICES_ERROR} message={NOTICES_ERROR_HINT} onRetry={() => void query.refetch()} />
  const data = query.data
  return (
    <section className="space-y-3" aria-label="Avisos do canal">
      <p className="text-sm text-muted-foreground">
        {NOTICES_INTRO}<Dica nome="Aviso do canal" texto={NOTICE_DICA} />
      </p>
      {data.items.length === 0 ? <EmptyState title={NOTICES_EMPTY} /> : (
        <>
          <NoticeTable accountId={accountId} items={data.items} />
          <Pager data={data} onPage={setPage} />
        </>
      )}
    </section>
  )
}

function Situation({ notice }: { notice: ChannelNoticeItem }) {
  const { tone, label } = noticeLook(notice.status)
  return (
    <span className="inline-flex items-center">
      <StatusChip tone={tone}>{label}</StatusChip>
      {notice.status === 'Ignored' ? <Dica nome="Ignorado" texto={IGNORED_DICA} /> : null}
    </span>
  )
}

function NoticeTable({ accountId, items }: { accountId: string; items: ChannelNoticeItem[] }) {
  return (
    <>
      <table className="hidden w-full text-sm sm:table">
        <caption className="sr-only">Avisos do canal desta conta</caption>
        <thead>
          <tr className="border-b border-border text-left text-xs uppercase text-muted-foreground">
            <th scope="col" className="py-2 pr-3 font-semibold">Assunto</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Número no canal</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Chegou em</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Situação</th>
            <th scope="col" className="py-2 font-semibold"><span className="sr-only">Ações</span></th>
          </tr>
        </thead>
        <tbody>
          {items.map((n) => (
            <tr key={n.id} className="border-b border-border align-top">
              <td className="py-2 pr-3 font-semibold">{noticeSubject(n.subject)}</td>
              <td className="py-2 pr-3 tabular-nums">{n.resourceId ?? '—'}</td>
              <td className="py-2 pr-3 tabular-nums">{formatDateTime(n.receivedAt)}</td>
              <td className="py-2 pr-3"><Situation notice={n} />{n.reason ? <p className="mt-1 text-xs text-muted-foreground">{n.reason}</p> : null}</td>
              <td className="py-2 text-right"><Reprocess accountId={accountId} notice={n} /></td>
            </tr>
          ))}
        </tbody>
      </table>
      <ul className="space-y-3 sm:hidden">
        {items.map((n) => (
          <li key={n.id} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
            <div className="flex items-center justify-between gap-2">
              <span className="font-semibold">{noticeSubject(n.subject)} <span className="tabular-nums">{n.resourceId ?? ''}</span></span>
              <Situation notice={n} />
            </div>
            <p className="text-xs text-muted-foreground">Chegou em <span className="tabular-nums">{formatDateTime(n.receivedAt)}</span></p>
            {n.reason ? <p className="text-xs text-muted-foreground">{n.reason}</p> : null}
            <Reprocess accountId={accountId} notice={n} />
          </li>
        ))}
      </ul>
    </>
  )
}

function Reprocess({ accountId, notice }: { accountId: string; notice: ChannelNoticeItem }) {
  const canEdit = useCan('marketplaces.edit')
  const client = useQueryClient()
  const [busy, setBusy] = useState(false)
  if (!notice.stalled || !canEdit) return null
  const run = async () => {
    setBusy(true)
    try {
      await reprocessChannelAccountNotice(accountId, notice.id)
      notifySuccess(REPROCESSED)
      await client.invalidateQueries({ queryKey: getListChannelAccountNoticesQueryKey(accountId) })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível processar o aviso de novo. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return <button type="button" className={secondary} disabled={busy} onClick={() => void run()}>{REPROCESS}</button>
}

function Pager({ data, onPage }: { data: ChannelNoticesPageDto; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))
  if (pages <= 1) return <p className="text-xs text-muted-foreground"><span className="tabular-nums">{data.total}</span> {data.total === 1 ? 'aviso' : 'avisos'}</p>
  return (
    <nav aria-label="Páginas de avisos" className="flex items-center justify-between gap-2 text-sm">
      <button type="button" className={secondary} disabled={data.page <= 1} onClick={() => onPage(data.page - 1)}>Anterior</button>
      <span>Página <span className="tabular-nums">{data.page}</span> de <span className="tabular-nums">{pages}</span></span>
      <button type="button" className={secondary} disabled={data.page >= pages} onClick={() => onPage(data.page + 1)}>Próxima</button>
    </nav>
  )
}
