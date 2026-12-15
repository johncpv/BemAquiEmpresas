import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { getListProductionReleaseRequestsQueryKey, useListProductionReleaseRequests } from '@/api/generated/bemaqui'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { KIND_LABEL, requestStatus } from '@/lib/production-release'
import { PageHeading } from '@/shell/PageHeading'
import { PendingActions, ReleaseEvidence } from './TenantReleasesTab'

/**
 * Fila "Liberações" da plataforma (LIB-01 CA 4 e 5; ADR 0063): pedidos de cobrança real e de emissão fiscal de todas as empresas, os pendentes primeiro,
 * com a evidência do pedido e "Aprovar" ou "Recusar" com o 2FA. A suspensão fica na aba "Liberações" do tenant.
 */
export function PlatformReleasesPage() {
  const client = useQueryClient()
  const queue = useListProductionReleaseRequests()
  const refresh = () => client.invalidateQueries({ queryKey: getListProductionReleaseRequestsQueryKey() })

  return (
    <>
      <PageHeading title="Liberações" />
      {queue.isPending ? <div className="space-y-3" aria-busy="true"><Skeleton className="h-32" /><Skeleton className="h-32" /></div>
        : queue.isError ? <ErrorState title="Não foi possível carregar a fila de liberações." onRetry={() => void queue.refetch()} />
          : queue.data.length === 0 ? <EmptyState title="Nenhum pedido de liberação." description="Quando o Proprietário de uma empresa pedir a cobrança real ou a emissão fiscal, o pedido aparece aqui e um alerta chega aos super admins." />
            : (
              <ul className="space-y-3">
                {queue.data.map((row) => {
                  const s = requestStatus(row.status, row.manual)
                  return (
                    <li key={row.id} className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <p className="flex flex-wrap items-center gap-2">
                          <span className="tabular-nums font-semibold">nº {row.number}</span>
                          <span>{KIND_LABEL[row.kind] ?? row.kind}</span>
                          <Link to="/plataforma/tenants/$key" params={{ key: row.tenantKey }} search={{ aba: 'liberacoes' }} className="font-semibold text-primary">{row.tenantName}</Link>
                          <StatusChip tone={s.tone}>{s.label}</StatusChip>
                        </p>
                        <span className="tabular-nums text-muted-foreground">{formatDateTime(row.requestedAt)}{row.requestedByName ? ` por ${row.requestedByName}` : ''}</span>
                      </div>
                      {row.decisionReason ? <p><span className="text-muted-foreground">Motivo: </span>{row.decisionReason}</p> : null}
                      {row.status === 'Pending' ? (
                        <>
                          <ReleaseEvidence row={row} />
                          <PendingActions row={row} onDone={refresh} />
                        </>
                      ) : null}
                    </li>
                  )
                })}
              </ul>
            )}
    </>
  )
}
