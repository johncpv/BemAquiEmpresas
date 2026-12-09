import { Link } from '@tanstack/react-router'
import { useListChannelAccounts } from '@/api/generated/bemaqui'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { PageHeading } from '@/shell/PageHeading'
import { IntegrationsNav } from '../settings/integrations/IntegrationsNav'
import { AccountStatusChip } from './AccountStatusChip'
import { BuyerDataRetention } from './BuyerDataRetention'
import { accountTitle, ACCOUNTS_ERROR } from './channels'

/**
 * Configurações → Integrações → Canais de venda (MKT-00a CA 20): um só cartão, com os chips das contas e o link para o módulo. As credenciais do
 * aplicativo do ERP nos canais não aparecem aqui: são da plataforma. MKT-00o: o prazo para eliminar os dados do comprador, um por empresa.
 */
export function IntegrationChannelsPage() {
  const query = useListChannelAccounts()
  return (
    <>
      <PageHeading title="Integrações" description="Conexões do sistema com outros serviços." />
      <IntegrationsNav />
      <section aria-label="Canais de venda" className="max-w-xl space-y-3 rounded-md border border-border bg-card p-4">
        <h2 className="font-semibold">Canais de venda</h2>
        {query.isPending ? <Skeleton className="h-10" /> : null}
        {query.isError ? <ErrorState title="Não foi possível carregar as contas." message={ACCOUNTS_ERROR} onRetry={() => void query.refetch()} /> : null}
        {query.data && query.data.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma conta conectada ainda.</p> : null}
        {query.data && query.data.length > 0 ? (
          <ul className="space-y-2">
            {query.data.map((a) => (
              <li key={a.id} className="flex flex-wrap items-center gap-2 text-sm"><AccountStatusChip account={a} /><span>{accountTitle(a)}</span></li>
            ))}
          </ul>
        ) : null}
        <Link to="/app/canais/contas" className="inline-block text-sm font-semibold text-primary">Abrir Canais de venda</Link>
      </section>
      <BuyerDataRetention />
    </>
  )
}
