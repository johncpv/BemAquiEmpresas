import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import type { ColumnDef } from '@tanstack/react-table'
import { Barcode, Layers } from 'lucide-react'
import { getExportItemsUrl, useListItemCategories, useListItems } from '@/api/generated/bemaqui'
import type { ItemListItem, ItemType, SupplyMode } from '@/api/generated/model'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableFilters, useTableSearch } from '@/components/data-table/table-search'
import { ExportMenu } from '@/components/ui/export-menu'
import { StatusChip } from '@/components/ui/status-chip'
import { Can } from '@/pages/ModuleGate'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { barcodeSummary, formatNcm, SUPPLY_LABELS, TYPE_LABELS, useTypeOptions } from './item-labels'
import { SupplyModeBatch } from './SupplyModeBatch'

const quantity = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 })

/**
 * Estoque → Itens (CAD-02a CA 19): lista server-side com busca por código ou nome e filtros por tipo, categoria e situação na URL. PDV-17: com o
 * Catálogo de produtos, mostra o código de barras do produto (o que o caixa bipa) e a busca acha por ele.
 */
export function ItemsPage() {
  const [search] = useTableSearch()
  const { tipo, categoria, suprimento, inativos } = useTableFilters(['tipo', 'categoria', 'suprimento'])
  const canEdit = useCan('inventory.edit')
  const hasCatalog = useCan('catalog.view')
  const [selected, setSelected] = useState<string[]>([])
  const categories = useListItemCategories()
  const typeOptions = useTypeOptions()
  const type = typeOptions.some((o) => o.value === tipo) ? (tipo as ItemType) : undefined
  const supplyMode = suprimento === 'Buy' || suprimento === 'Make' ? (suprimento as SupplyMode) : undefined
  const filters = { q: search.q, type, categoryId: categoria || undefined, supplyMode, includeInactive: inativos === 'true', sort: search.sort }
  const query = useListItems({ ...filters, page: search.page, pageSize: search.pageSize })

  const columns: ColumnDef<ItemListItem>[] = [
    { id: 'code', header: 'Código', meta: { sortField: 'code' }, cell: ({ row: { original: i } }) => <span className="font-mono">{i.code}</span> },
    { id: 'name', header: 'Nome', meta: { sortField: 'name' }, cell: ({ row: { original: i } }) => i.name },
    ...(hasCatalog ? [{
      id: 'barcode', header: 'Código de barras',
      cell: ({ row: { original: i } }) => <span className="tabular-nums">{barcodeSummary(i.barcode, i.barcodeCount) ?? '—'}</span>,
    } satisfies ColumnDef<ItemListItem>] : []),
    { id: 'type', header: 'Tipo', cell: ({ row: { original: i } }) => TYPE_LABELS[i.type] },
    { id: 'supply', header: 'Como é suprido', meta: { secondary: true }, cell: ({ row: { original: i } }) => (i.type === 'Service' ? '—' : SUPPLY_LABELS[i.supplyMode ?? 'Buy']) },
    { id: 'category', header: 'Categoria', meta: { secondary: true }, cell: ({ row: { original: i } }) => i.categoryName ?? '—' },
    { id: 'unit', header: 'Unidade', cell: ({ row: { original: i } }) => i.unitCode },
    { id: 'ncm', header: 'NCM', meta: { secondary: true }, cell: ({ row: { original: i } }) => <span className="tabular-nums">{formatNcm(i.ncm) || '—'}</span> },
    {
      id: 'tracking', header: 'Lote/série', meta: { secondary: true }, cell: ({ row: { original: i } }) => (
        <span className="flex gap-2 text-xs">
          {i.tracksLot ? <span className="inline-flex items-center gap-1"><Layers aria-hidden="true" className="size-3.5" />Lote</span> : null}
          {i.tracksSerial ? <span className="inline-flex items-center gap-1"><Barcode aria-hidden="true" className="size-3.5" />Série</span> : null}
          {!i.tracksLot && !i.tracksSerial ? '—' : null}
        </span>
      ),
    },
    { id: 'min', header: 'Mínimo', meta: { numeric: true, secondary: true }, cell: ({ row: { original: i } }) => <span className="tabular-nums">{quantity.format(i.minStock)}</span> },
    { id: 'status', header: 'Situação', cell: ({ row: { original: i } }) => <StatusChip tone={i.isActive ? 'ok' : 'neutral'}>{i.isActive ? 'Ativo' : 'Inativo'}</StatusChip> },
  ]

  return (
    <>
      <PageHeading title="Estoque: Itens" description="Matérias-primas, componentes, produtos e serviços."
        actions={
          <>
            {canEdit ? (
              <>
                <SupplyModeBatch ids={selected} mode="Make" onDone={() => setSelected([])} />
                <SupplyModeBatch ids={selected} mode="Buy" onDone={() => setSelected([])} />
              </>
            ) : null}
            <Can perm="inventory.create">
              <Link to="/app/estoque/itens/novo" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Novo item</Link>
            </Can>
          </>
        } />
      <DataTable
        label="Itens"
        columns={columns}
        query={query}
        getRowId={(i) => i.id}
        rowHref={(i) => `/app/estoque/itens/${i.id}`}
        searchPlaceholder={hasCatalog ? 'Buscar pelo código, nome ou código de barras' : 'Buscar pelo código ou nome'}
        toolbar={<ExportMenu formats={['xlsx']} fileBase="itens" empty={query.data?.total === 0} url={(format) => getExportItemsUrl({ ...filters, format })} />}
        filters={[
          { key: 'tipo', label: 'Tipo', options: typeOptions },
          { key: 'suprimento', label: 'Como é suprido', options: [{ value: 'Buy', label: SUPPLY_LABELS.Buy }, { value: 'Make', label: SUPPLY_LABELS.Make }] },
          { key: 'categoria', label: 'Categoria', options: (categories.data ?? []).map((c) => ({ value: c.id, label: c.name })) },
        ]}
        inactiveFilter
        selectable={canEdit ? { selected, onChange: setSelected, rowLabel: (i) => i.name } : undefined}
        empty={{
          title: 'Cadastre o primeiro item: matéria-prima, componente ou produto acabado.',
          description: 'Use o mesmo código do sistema antigo. O tipo sugere o lote, a série e a garantia.',
          action: <Can perm="inventory.create"><Link to="/app/estoque/itens/novo" className="text-sm font-semibold text-primary">Novo item</Link></Can>,
        }}
      />
    </>
  )
}
