import { Link } from '@tanstack/react-router'
import { useGetChannelPendingsSummary, useListChannelAccounts } from '@/api/generated/bemaqui'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { PageHeading } from '@/shell/PageHeading'
import { AccountStatusChip } from './AccountStatusChip'
import { StockSendCard } from './ChannelHeldPage'
import { HealthSummary } from './HealthSummary'
import { ChannelMonthResult } from './ChannelMonthResult'
import { ConnectAccountButton } from './ChannelsStartPage'
import { accountLook, accountTitle, ACCOUNTS_ERROR } from './channels'

/**
 * Canais de venda → Visão geral (MKT-00a CA 20): as contas e a situação de cada uma. Sem conta, o vazio explica o que o módulo faz e aponta o próximo passo.
 */
export function ChannelsOverviewPage() {
  const query = useListChannelAccounts()
  return (
    <>
      <PageHeading title="Canais de venda" actions={<ConnectAccountButton />} description="Conecte a conta que você já tem no marketplace, receba os pedidos aqui e mantenha estoque e preço certos." />
      {query.isPending ? <div className="space-y-2" aria-busy="true"><Skeleton className="h-16" /><Skeleton className="h-16" /></div> : null}
      {query.isError ? <ErrorState title="Não foi possível carregar as contas." message={ACCOUNTS_ERROR} onRetry={() => void query.refetch()} /> : null}
      {query.data && query.data.length === 0 ? (
        <EmptyState title="Nenhuma conta conectada."
          description="Conecte a conta que você já tem no marketplace para receber os pedidos e manter o estoque certo. A conexão de cada canal chega em etapas; as contas aparecem aqui assim que existirem."
          action={<Link to="/app/canais/contas" className="rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">Ver as contas</Link>} />
      ) : null}
      {/* MKT-00n: a primeira coisa na tela é quanto vendeu e quanto sobrou no mês, por conta. */}
      {query.data && query.data.length > 0 ? <ChannelMonthResult /> : null}
      {query.data && query.data.length > 0 ? (
        <section aria-label="Saúde da integração" className="mb-4 space-y-2">
          <h2 className="font-semibold">Saúde da integração</h2>
          <HealthSummary link />
        </section>
      ) : null}
      {query.data && query.data.length > 0 ? <StockSendCard /> : null}
      {query.data && query.data.length > 0 ? (
        <section aria-label="Pendências e ocorrências" className="mb-4 grid gap-3 sm:grid-cols-2">
          <PendingsCard />
          <div className="rounded-md border border-border bg-card p-3">
            <h2 className="font-semibold">Ocorrências</h2>
            <p className="text-sm text-muted-foreground">Reclamações, devoluções e notas a cancelar aparecem aqui quando os pedidos chegarem.</p>
          </div>
        </section>
      ) : null}
      {query.data && query.data.length > 0 ? (
        <section aria-label="Situação das contas" className="space-y-3">
          <p className="text-sm text-muted-foreground">
            <span className="tabular-nums">{query.data.filter((a) => accountLook(a).label === 'Conectada').length}</span> de <span className="tabular-nums">{query.data.length}</span> conectadas.
          </p>
          <ul className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
            {query.data.map((a) => (
              <li key={a.id} className="space-y-2 rounded-md border border-border bg-card p-3">
                <AccountStatusChip account={a} />
                <Link to="/app/canais/contas/$id" params={{ id: a.id }} className="block font-semibold text-primary hover:underline">{accountTitle(a)}</Link>
              </li>
            ))}
          </ul>
          <Link to="/app/canais/contas" className="inline-block text-sm font-semibold text-primary">Ver todas as contas</Link>
        </section>
      ) : null}
    </>
  )
}

/** Contador das pendências (MKT-00j2 CA 20): quantas, quantas críticas e o caminho direto para a fila. */
function PendingsCard() {
  const summary = useGetChannelPendingsSummary()
  return (
    <div className="space-y-1 rounded-md border border-border bg-card p-3">
      <h2 className="font-semibold">Pendências</h2>
      {summary.isPending ? <Skeleton className="h-6" /> : null}
      {summary.isError ? <p className="text-sm text-muted-foreground">Não foi possível carregar as pendências.</p> : null}
      {summary.data && summary.data.total === 0 ? <p className="text-sm text-muted-foreground">Nenhuma pendência. Tudo certo com os pedidos do canal.</p> : null}
      {summary.data && summary.data.total > 0 ? (
        <p className="text-sm">
          <span className="font-semibold tabular-nums">{summary.data.total}</span> {summary.data.total === 1 ? 'pedido espera' : 'pedidos esperam'} uma decisão sua
          {summary.data.critical > 0 ? <>, <span className="font-semibold text-crit-ink tabular-nums">{summary.data.critical}</span> {summary.data.critical === 1 ? 'crítico' : 'críticos'}</> : null}.
        </p>
      ) : null}
      <Link to="/app/canais/pendencias" className="inline-block text-sm font-semibold text-primary">Ver as pendências</Link>
    </div>
  )
}
