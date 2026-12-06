import { useMemo } from 'react'
import type { DreComparison } from '@/api/generated/model'
import { type TreeColumn, TreeTable } from '@/components/ui/tree-table'
import { formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { type DreCompareNode, isCritical, isDrillable, toCompareTree } from './dre'
import type { DreCellTarget } from './DreTable'

/**
 * "Comparar centros de custo" (FIN-11 CA 2): uma coluna por centro no período e o total. Clicar numa célula de conta ou de grupo abre os
 * documentos daquele centro (CA 4); no Total, os de todos os centros da comparação.
 */
export function DreCompareTable({ comparison, totalCenters, onOpen }: { comparison: DreComparison; totalCenters: string | undefined; onOpen: (target: DreCellTarget) => void }) {
  const nodes = useMemo(() => toCompareTree(comparison.rows), [comparison.rows])
  const cols = comparison.columns
  const columns: TreeColumn<DreCompareNode>[] = [
    ...cols.map((c, i): TreeColumn<DreCompareNode> => ({ key: c.key, header: c.label, numeric: true, cell: (n) => formatMoney(n.row.values[i] ?? 0) })),
    { key: 'total', header: 'Total', numeric: true, cell: (n) => formatMoney(n.row.total) },
  ]
  const valueOf = (n: DreCompareNode, c: number) => (c < cols.length ? n.row.values[c] : n.row.total)
  return (
    <TreeTable<DreCompareNode>
      label="Demonstração de resultado por centro de custo"
      nodes={nodes}
      columns={columns}
      labelHeader="Linha"
      searchable={false}
      defaultExpanded="roots"
      cellNavigation
      stickyLabel
      renderLabel={(n) => (
        <span className={cn('inline-flex flex-wrap items-center gap-1', n.row.kind !== 'Account' && 'font-semibold')}>
          {n.row.code ? <span className="tabular-nums text-muted-foreground">{n.row.code}</span> : null}
          <span>{n.row.label}</span>
        </span>
      )}
      canActivate={(n, c) => isDrillable(n.row) && c <= cols.length}
      onActivateCell={(n, c) => onOpen({ row: n.row, month: null, costCenters: c < cols.length ? cols[c].key : totalCenters, costCenterLabel: c < cols.length ? cols[c].label : undefined })}
      rowClassName={(n) => cn(n.row.kind === 'Subtotal' && 'bg-muted/60', n.row.kind === 'Memo' && 'text-muted-foreground')}
      cellClassName={(n, c) => cn(isCritical(n.row, valueOf(n, c)) && 'font-semibold text-crit-ink', n.row.kind !== 'Account' && 'font-semibold')}
    />
  )
}
