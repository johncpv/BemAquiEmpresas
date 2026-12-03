import { Link, useNavigate } from '@tanstack/react-router'
import type { ColumnDef } from '@tanstack/react-table'
import { useListConfigurations } from '@/api/generated/bemaqui'
import type { ConfigurationRow } from '@/api/generated/model'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableFilters, useTableSearch } from '@/components/data-table/table-search'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { CONFIGURATOR_DICAS } from './dicas'
import { MEMORIAL_TABS, memorialChips, memorialPath, statusChip, tabOf } from './memorial'
import { NewMemorial } from './NewMemorial'

const ORIGIN_LABEL: Record<string, string> = { Quote: 'Orçamento', Project: 'Projeto', Standalone: 'Avulso' }

/**
 * Configurador de produto → Memoriais (CFG-03a CA 34): abas A validar (padrão, pedidas no topo), Validados e Todos; "Só as pedidas"; busca pelo número;
 * selos de pendência, valor a validar, regras desatualizadas e bloqueio. "Novo memorial" para quem calcula.
 */
export function MemorialsPage() {
  const [search, setSearch] = useTableSearch()
  const { aba, pedidas } = useTableFilters(['aba', 'pedidas'])
  const tab = tabOf(aba)
  const requested = pedidas === 'true'
  const query = useListConfigurations({ tab: tab.api, requested: requested || undefined, q: search.q, page: search.page, pageSize: search.pageSize })
  const canCalculate = useCan('configurator.configure')
  const navigate = useNavigate()
  const go = (patch: Record<string, unknown>) => setSearch({ page: 1, ...patch } as never)

  const columns: ColumnDef<ConfigurationRow>[] = [
    {
      id: 'number', header: 'Número', cell: ({ row: { original: r } }) => (
        <Link to={memorialPath(r.id) as never} className="font-semibold tabular-nums text-primary hover:underline">{r.number}{r.revision > 0 ? ` rev. ${r.revision}` : ''}</Link>
      ),
    },
    { id: 'product', header: 'Produto', cell: ({ row: { original: r } }) => (r.productCode ? `${r.productCode} · ${r.productName ?? ''}` : <span className="text-muted-foreground">Produto não definido</span>) },
    { id: 'configurator', header: 'Configurador', meta: { secondary: true }, cell: ({ row: { original: r } }) => r.configuratorName },
    {
      id: 'status', header: 'Situação', cell: ({ row: { original: r } }) => {
        const chip = statusChip(r)
        return (
          <span className="flex flex-wrap gap-1">
            <StatusChip tone={chip.tone}>{chip.label}</StatusChip>
            {r.status === 'Suggested' ? memorialChips(r).map((c) => <StatusChip key={c.label} tone={c.tone}>{c.label}</StatusChip>) : null}
            {r.validationRequestedAt && r.status === 'Suggested' ? <StatusChip tone="info">Validação pedida</StatusChip> : null}
          </span>
        )
      },
    },
    { id: 'origin', header: 'Origem', meta: { secondary: true }, cell: ({ row: { original: r } }) => ORIGIN_LABEL[r.origin] ?? r.origin },
    {
      id: 'calculated', header: 'Calculado', meta: { secondary: true }, cell: ({ row: { original: r } }) => (
        <span className="tabular-nums">{formatDateTime(r.calculatedAt)}{r.calculatedByName ? ` · ${r.calculatedByName}` : ''}</span>
      ),
    },
  ]

  return (
    <>
      <PageHeading title="Memoriais"
        description={<span className="inline-flex items-center">O resultado de cada configurador para uma obra, até a validação da Engenharia.<Dica nome="Memorial de cálculo" texto={CONFIGURATOR_DICAS.memorial} /></span>}
        actions={canCalculate ? <NewMemorial onSaved={(id) => void navigate({ to: memorialPath(id) as never })} /> : undefined} />
      <div className="mb-3 flex flex-wrap items-center gap-3">
        <div role="group" aria-label="Situação" className="inline-flex rounded-md border border-border bg-card p-0.5">
          {MEMORIAL_TABS.map((t) => (
            <button key={t.value} type="button" aria-pressed={t.value === tab.value} onClick={() => go({ aba: t.value === 'a-validar' ? undefined : t.value })}
              className={cn('rounded px-3 py-1.5 text-sm font-semibold', t.value === tab.value ? 'bg-primary text-primary-foreground' : 'text-muted-foreground')}>{t.label}</button>
          ))}
        </div>
        <label className="inline-flex items-center gap-2 text-sm">
          <input type="checkbox" checked={requested} onChange={(e) => go({ pedidas: e.target.checked ? 'true' : undefined })} />
          Só as pedidas<Dica nome="Pedidas" texto="Memoriais em que alguém clicou em Pedir validação. Aparecem primeiro na aba A validar." />
        </label>
      </div>
      <DataTable label="Memoriais" columns={columns} query={query} getRowId={(r) => r.id} searchPlaceholder="Buscar pelo número (CFG-2026-0001)"
        rowHref={(r) => memorialPath(r.id)}
        rowClassName={(r) => (r.status === 'Suggested' && r.blocked ? 'border-l-4 border-l-crit' : r.status === 'Suggested' && (r.hasPending || r.rulesOutdated) ? 'border-l-4 border-l-warn' : undefined)}
        empty={tab.value === 'a-validar'
          ? { title: 'Nada a validar.', description: 'Os memoriais feitos nos orçamentos aparecem aqui.', action: canCalculate ? <NewMemorial onSaved={(id) => void navigate({ to: memorialPath(id) as never })} /> : undefined }
          : { title: 'Nenhum memorial aqui.', description: 'Os memoriais validados e os de outras situações aparecem nesta aba.' }} />
    </>
  )
}
