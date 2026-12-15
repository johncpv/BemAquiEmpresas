import { Link } from '@tanstack/react-router'
import { useListMakeShortages } from '@/api/generated/bemaqui'
import type { MakeShortageRow } from '@/api/generated/model'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { COMPONENT_DICAS } from '../orders/component-orders'
import { orderSummary, quantityText } from './make-shortages'

const link = 'font-semibold text-primary tabular-nums hover:underline'

/**
 * CFG-05b B-7: cada OS que precisa do item leva a "Gerar OS do conjunto" já com a OS de origem e o item; se a OS do conjunto já existe, o link
 * abre ela.
 */
function Orders({ row, canCreate }: { row: MakeShortageRow; canCreate: boolean }) {
  return (
    <span className="flex flex-col gap-y-1">
      {row.orders.map((o) => (
        <span key={o.orderId} className="flex flex-wrap items-center gap-x-3">
          <Link to="/app/producao/os/$id" params={{ id: o.orderId }} search={{ aba: 'material' } as never} className={link}>{orderSummary(o)}</Link>
          {o.componentOrderId ? (
            <Link to="/app/producao/os/$id" params={{ id: o.componentOrderId }} className="text-xs font-semibold text-primary hover:underline">Abrir a {o.componentOrderNumber}</Link>
          ) : canCreate ? (
            <Link to="/app/producao/os/$id" params={{ id: o.orderId }} search={{ conjunto: row.itemId } as never} className="text-xs font-semibold text-primary hover:underline">Gerar OS do conjunto</Link>
          ) : null}
        </span>
      ))}
    </span>
  )
}

function Maker({ row }: { row: MakeShortageRow }) {
  if (!row.hasOpenFabricationOrder) return <StatusChip tone="warn">Sem OS de fabricação</StatusChip>
  return (
    <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
      <StatusChip tone="ok">Já tem OS</StatusChip>
      {row.openFabricationOrders.map((o) => <Link key={o.orderId} to="/app/producao/os/$id" params={{ id: o.orderId }} className={link}>{o.orderNumber}</Link>)}
    </span>
  )
}

/**
 * Produção → "Fabricados em falta" (CFG-05a CA 7 e 13): os itens marcados Fabricado que faltam nas OS, com a quantidade, as OS que precisam deles, a
 * data mais próxima e se já existe OS de fabricação aberta. Só leitura e sem custo. A 400 px a lista vira cartões.
 */
export function MakeShortagesPage() {
  const query = useListMakeShortages()
  const canCreate = useCan('production.create')
  const rows = query.data?.rows ?? []
  return (
    <>
      <PageHeading title="Produção: Fabricados em falta"
        description="Itens que você fabrica e estão faltando nas OS. A falta deles não vira solicitação de compra: é daqui que o PCP manda fabricar." />
      <p className="mb-3 inline-flex items-center text-sm text-muted-foreground">Em cada OS, "Gerar OS do conjunto" abre a OS com o item já escolhido.<Dica nome="OS do conjunto" texto={COMPONENT_DICAS.conjunto} /></p>
      {query.isPending ? <Skeleton className="h-40" /> : query.isError ? <ErrorState title="Não foi possível carregar os fabricados em falta." onRetry={() => query.refetch()} /> : rows.length === 0 ? (
        <EmptyState title="Nenhum fabricado em falta."
          description="Quando um item marcado como Fabricado faltar numa OS, ele aparece aqui. Para marcar um item, abra Estoque, Itens e escolha Como é suprido: Fabricado."
          action={<Link to="/app/estoque/itens" className="text-sm font-semibold text-primary">Ver os itens</Link>} />
      ) : (
        <>
          <p className="mb-2 text-sm text-muted-foreground tabular-nums">
            {rows.length === 1 ? '1 item em falta' : `${rows.length} itens em falta`} · {query.data?.withoutOpenOrder ?? 0} sem OS de fabricação
          </p>
          <div className="overflow-x-auto rounded-md border border-border bg-card max-sm:hidden">
            <table className="w-full text-sm">
              <caption className="sr-only">Fabricados em falta</caption>
              <thead className="border-b border-border text-left text-xs uppercase text-muted-foreground">
                <tr>
                  <th className="p-2">Item</th><th className="p-2 text-right">Falta</th><th className="p-2">OS que precisam</th>
                  <th className="p-2"><span className="inline-flex items-center">Precisa em<Dica nome="Precisa em" texto="A data mais próxima: o início previsto da OS que precisa do item." /></span></th>
                  <th className="p-2">Fabricação</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-border">
                {rows.map((r) => (
                  <tr key={r.itemId} className="align-top">
                    <td className="p-2"><span className="font-medium">{r.itemName}</span><span className="block text-xs tabular-nums text-muted-foreground">{r.itemCode}</span></td>
                    <td className="p-2 text-right tabular-nums">{quantityText(r.shortQty)} {r.unitCode}</td>
                    <td className="p-2"><Orders row={r} canCreate={canCreate} /></td>
                    <td className="p-2 tabular-nums">{r.nearestDate ? formatDate(r.nearestDate) : '—'}</td>
                    <td className="p-2"><Maker row={r} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <ul className="space-y-2 sm:hidden" aria-label="Fabricados em falta">
            {rows.map((r) => (
              <li key={r.itemId} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
                <p className="font-semibold">{r.itemName} <span className="font-normal tabular-nums text-muted-foreground">{r.itemCode}</span></p>
                <p className="tabular-nums">Falta {quantityText(r.shortQty)} {r.unitCode}{r.nearestDate ? ` · precisa em ${formatDate(r.nearestDate)}` : ''}</p>
                <Orders row={r} canCreate={canCreate} />
                <Maker row={r} />
              </li>
            ))}
          </ul>
        </>
      )}
    </>
  )
}
