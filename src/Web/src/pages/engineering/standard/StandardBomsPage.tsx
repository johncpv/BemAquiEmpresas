import { Link, useNavigate } from '@tanstack/react-router'
import type { ColumnDef } from '@tanstack/react-table'
import { useState } from 'react'
import { listStandardBomProductOptions, useListStandardBoms } from '@/api/generated/bemaqui'
import type { StandardBomProductOption, StandardBomSummary } from '@/api/generated/model'
import { Combobox } from '@/components/form/combobox'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableSearch } from '@/components/data-table/table-search'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { BOM_DICAS } from '../boms/boms'
import { standardPath, standardSituation } from './standard-boms'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'

/**
 * Engenharia → Estruturas padrão (ENG-03 CA 1): os produtos acabados com estrutura, a revisão liberada e o rascunho; busca por código ou nome;
 * "Nova estrutura padrão" escolhe o produto e abre a tela dele (onde nasce a estrutura, vazia ou da BOM de uma OS).
 */
export function StandardBomsPage() {
  const [search] = useTableSearch()
  const query = useListStandardBoms({ q: search.q, page: search.page, pageSize: search.pageSize })
  const canCreate = useCan('engineering.create')
  const columns: ColumnDef<StandardBomSummary>[] = [
    {
      id: 'product', header: 'Produto', cell: ({ row: { original: r } }) => (
        <span>
          <Link to={standardPath(r.itemId) as never} className="font-semibold text-primary hover:underline">{r.itemCode} · {r.itemName}</Link>
          {!r.itemActive ? <span className="ml-1"><StatusChip tone="warn">Item inativo</StatusChip></span> : null}
        </span>
      ),
    },
    {
      id: 'situation', header: 'Situação', cell: ({ row: { original: r } }) => {
        const s = standardSituation(r)
        return <StatusChip tone={s.tone}>{s.label}</StatusChip>
      },
    },
    { id: 'lines', header: 'Componentes', meta: { numeric: true, secondary: true }, cell: ({ row: { original: r } }) => (r.releasedRevision == null ? '—' : r.releasedLineCount) },
    { id: 'released', header: 'Liberada em', meta: { secondary: true }, cell: ({ row: { original: r } }) => (r.releasedAt ? formatInstantDate(r.releasedAt) : '—') },
  ]
  return (
    <>
      <PageHeading title="Estruturas padrão"
        description={<span className="inline-flex items-center">O modelo de cada produto acabado ou item fabricado: componentes e quantidades para uma unidade.<Dica nome="Estrutura padrão" texto={BOM_DICAS.estrutura} /><Dica nome="Item fabricado" texto={BOM_DICAS.fabricado} /></span>}
        actions={canCreate ? <NewStandardBom /> : undefined} />
      <DataTable label="Estruturas padrão" columns={columns} query={query} getRowId={(r) => r.itemId} searchPlaceholder="Buscar pelo código ou nome do produto"
        empty={{ title: 'Nenhuma estrutura padrão ainda.', description: 'Cadastre a estrutura de um produto acabado ou de um item fabricado. As BOMs das próximas OS do produto partem dela, sem redigitar.' }} />
    </>
  )
}

/** "Nova estrutura padrão" (CA 2; CFG-05b A-1): escolhe o produto acabado ou o item fabricado e abre a tela dele; produto que já tem estrutura abre a que existe. */
function NewStandardBom() {
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const [picked, setPicked] = useState<StandardBomProductOption | null>(null)
  const [found] = useState(() => new Map<string, StandardBomProductOption>())
  return (
    <ConfirmDialog open={open} onOpenChange={(o) => { setOpen(o); if (!o) setPicked(null) }} verb={picked?.hasStandard ? 'Abrir estrutura' : 'Continuar'} done="Abrindo a estrutura"
      title="Nova estrutura padrão" description="Escolha o produto acabado ou o item fabricado. Na próxima tela, a estrutura nasce vazia ou a partir da BOM de uma OS do produto."
      trigger={<button type="button" className={primary}>Nova estrutura padrão</button>}
      preconditions={[{ ok: !!picked, text: 'Escolha o produto.' }]}
      onConfirm={async () => { if (picked) await navigate({ to: standardPath(picked.id) as never }) }}>
      <label className="block space-y-1 text-sm font-medium">
        <span>Produto acabado ou item fabricado</span>
        <Combobox aria-label="Produto acabado ou item fabricado" queryKey={['standard-bom-products']} placeholder="Buscar pelo código ou nome"
          search={async (term) => {
            const options = await listStandardBomProductOptions({ q: term || undefined })
            options.forEach((o) => found.set(o.id, o))
            return options.map((o) => ({ id: o.id, label: `${o.code} · ${o.name}`, hint: o.hasStandard ? 'já tem estrutura' : o.unitCode }))
          }}
          selected={picked ? { id: picked.id, label: `${picked.code} · ${picked.name}` } : null}
          onChange={(o) => setPicked(o ? found.get(o.id) ?? null : null)} />
      </label>
      {picked?.hasStandard ? <p className="text-xs text-muted-foreground">Este produto já tem estrutura padrão. Abra para revisar.</p> : null}
    </ConfirmDialog>
  )
}
