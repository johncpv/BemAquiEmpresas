import { Link } from '@tanstack/react-router'
import { useListChannelAccounts } from '@/api/generated/bemaqui'
import type { ChannelAccountSummary } from '@/api/generated/model'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { AccountStatusChip } from './AccountStatusChip'
import { ConnectAccountButton } from './ChannelsStartPage'
import { accountTitle, ACCOUNTS_ERROR, CHANNEL_DICAS, EMPTY_ACCOUNTS, NOT_RELEASED_REASON } from './channels'

/**
 * Canais de venda → Contas (MKT-00a CA 19): conta ("{Canal} — {apelido}"), situação com ícone e texto e a data da conexão. Na tela larga é tabela;
 * a 400 px vira cartões de uma coluna com a situação no topo.
 */
export function ChannelAccountsPage() {
  const query = useListChannelAccounts()
  return (
    <>
      <PageHeading title="Contas"
        actions={<ConnectAccountButton />}
        description={<span className="inline-flex items-center">As contas que a empresa tem em cada canal de venda.<Dica nome="Conta do canal" texto={CHANNEL_DICAS.conta} /></span>} />
      <AccountList query={query} />
    </>
  )
}

export function AccountList({ query }: { query: { isPending: boolean; isError: boolean; data?: ChannelAccountSummary[]; refetch: () => unknown } }) {
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-12" /><Skeleton className="h-12" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar as contas." message={ACCOUNTS_ERROR} onRetry={() => void query.refetch()} />
  if (query.data.length === 0) return <EmptyState title="Nenhuma conta conectada." description={EMPTY_ACCOUNTS.replace('Nenhuma conta conectada. ', '')} />
  const rows = query.data
  return (
    <>
      <table className="hidden w-full text-sm md:table">
        <caption className="sr-only">Contas de canal de venda</caption>
        <thead>
          <tr className="border-b border-border text-left text-xs uppercase text-muted-foreground">
            <th scope="col" className="py-2 pr-3 font-semibold">Conta</th>
            <th scope="col" className="py-2 pr-3 font-semibold">Situação</th>
            <th scope="col" className="py-2 font-semibold">Conectada em</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((a) => (
            <tr key={a.id} className="border-b border-border">
              <td className="py-2 pr-3"><Link to="/app/canais/contas/$id" params={{ id: a.id }} className="font-semibold text-primary hover:underline">{accountTitle(a)}</Link></td>
              <td className="py-2 pr-3">
                <AccountStatusChip account={a} />
                {!a.channelReleased ? <span className="mt-1 block text-xs text-muted-foreground">{NOT_RELEASED_REASON}</span> : null}
              </td>
              <td className="py-2 tabular-nums">{formatInstantDate(a.connectedAt)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <ul className="space-y-3 md:hidden">
        {rows.map((a) => (
          <li key={a.id} className="space-y-2 rounded-md border border-border bg-card p-3">
            <div><AccountStatusChip account={a} /></div>
            <Link to="/app/canais/contas/$id" params={{ id: a.id }} className="block font-semibold text-primary">{accountTitle(a)}</Link>
            {!a.channelReleased ? <p className="text-xs text-muted-foreground">{NOT_RELEASED_REASON}</p> : null}
            <p className="text-xs text-muted-foreground">Conectada em <span className="tabular-nums">{formatInstantDate(a.connectedAt)}</span></p>
          </li>
        ))}
      </ul>
    </>
  )
}
