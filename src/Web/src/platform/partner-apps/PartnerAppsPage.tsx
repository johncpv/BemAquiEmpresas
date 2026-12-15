import { Link } from '@tanstack/react-router'
import type { ColumnDef } from '@tanstack/react-table'
import { useListPartnerApps } from '@/api/generated/bemaqui'
import type { PartnerAppListItem } from '@/api/generated/model'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableFilters, useTableSearch } from '@/components/data-table/table-search'
import { StatusChip } from '@/components/ui/status-chip'
import { initialsOf } from '@/pages/settings/integrations/partner-app'
import { PageHeading } from '@/shell/PageHeading'
import { PARTNER_APP_STATUS, partnerAppStatus } from './partner-app-rules'

const NEW_BUTTON = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'

const columns: ColumnDef<PartnerAppListItem>[] = [
  {
    id: 'nome',
    header: 'Aplicativo',
    cell: ({ row: { original: a } }) => (
      <span className="flex items-center gap-2">
        <span aria-hidden="true" className="grid size-7 shrink-0 place-items-center rounded-sm bg-muted text-xs font-bold">{initialsOf(a.name)}</span>
        <Link to="/plataforma/aplicativos-parceiros/$clientId" params={{ clientId: a.clientId }} className="font-semibold text-primary">{a.name}</Link>
      </span>
    ),
  },
  { accessorKey: 'clientId', header: 'Identificador', meta: { secondary: true }, cell: (c) => <code className="text-xs">{c.getValue<string>()}</code> },
  { accessorKey: 'status', header: 'Situação', cell: (c) => { const s = partnerAppStatus(c.getValue<string>()); return <StatusChip tone={s.tone}>{s.label}</StatusChip> } },
  { accessorKey: 'releasedTenants', header: 'Empresas', meta: { numeric: true }, cell: (c) => <span className="tabular-nums">{c.getValue<number>()}</span> },
]

/**
 * Plataforma → Aplicativos parceiros (INT-11 CA 1 a 4): lista paginada, com a ordem do servidor (Suspenso e Em homologação primeiro, depois por nome),
 * busca por nome ou identificador e filtro por situação. A última chamada fica no detalhe.
 */
export function PartnerAppsPage() {
  const [search] = useTableSearch()
  const { status } = useTableFilters(['status'])
  const query = useListPartnerApps({ page: search.page, pageSize: search.pageSize, q: search.q, status })
  const newButton = <Link to="/plataforma/aplicativos-parceiros/novo" className={NEW_BUTTON}>Novo aplicativo</Link>
  return (
    <>
      <PageHeading title="Aplicativos parceiros">
        <div className="mt-2 flex flex-wrap items-center justify-between gap-2">
          <p className="text-muted-foreground">Os aplicativos de parceiros homologados que podem conectar às empresas.</p>
          {newButton}
        </div>
      </PageHeading>
      <DataTable
        label="Aplicativos parceiros"
        columns={columns}
        query={query}
        getRowId={(a) => a.clientId}
        searchPlaceholder="Buscar por nome ou identificador"
        filters={[{ key: 'status', label: 'Situação', options: Object.entries(PARTNER_APP_STATUS).map(([value, s]) => ({ value, label: s.label })) }]}
        rowClassName={(a) => (a.status === 'Suspended' ? 'border-l-4 border-l-crit' : undefined)}
        empty={{ title: 'Nenhum aplicativo parceiro cadastrado.', description: 'Cadastre o aplicativo de um parceiro para ele poder conectar às empresas.', action: newButton }}
      />
    </>
  )
}
