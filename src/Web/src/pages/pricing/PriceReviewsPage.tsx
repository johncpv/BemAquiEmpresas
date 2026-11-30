import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate } from '@tanstack/react-router'
import type { ColumnDef } from '@tanstack/react-table'
import { useState } from 'react'
import { applyPriceReviews, getListPriceReviewsQueryKey, keepPriceReviews, useListPriceReviews } from '@/api/generated/bemaqui'
import type { PriceReviewReason, PriceReviewView } from '@/api/generated/model'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableFilters, useTableSearch } from '@/components/data-table/table-search'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { NextSteps } from '@/components/ui/next-steps'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatMoney } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { formatPct, POLICY_PATH } from './pricing'
import { REASONS, applyItemsOf, changePct, doneText, previewOf, reasonOf } from './price-reviews'

const DICA_REASON = 'Por que o item está aqui: o preço da tabela ficou abaixo do mínimo, abaixo do sugerido (a margem caiu abaixo da meta) ou o sugerido mudou mais que o limite da política desde o último cálculo.'
const DICA_MARGIN = 'Margem de contribuição com o preço de hoje na tabela padrão, já tirando impostos, comissão e despesas "por dentro". Ao lado, a margem com o sugerido.'
const DICA_SUGGESTED = 'Preço que a política forma com o custo de agora. Entre parênteses, quanto mudou desde o cálculo anterior. A tabela só muda quando alguém aplica.'

const money = (value: number | null | undefined) => (value === null || value === undefined ? '—' : formatMoney(value))
const isReason = (value: string | undefined): value is PriceReviewReason => REASONS.some((r) => r.value === value)

/**
 * Precificação → Preços a revisar (PRC-05 CA 10 a 14): o custo mudou e o preço da tabela pede atenção. Aplicar o sugerido (um ou em lote, com
 * prévia e confirmação) ou manter o preço; a tabela nunca muda sozinha.
 */
export function PriceReviewsPage() {
  const [search] = useTableSearch()
  const { motivo } = useTableFilters(['motivo'])
  const reason = isReason(motivo) ? motivo : undefined
  const canDecide = useCan('catalog.edit_price')
  const [selected, setSelected] = useState<string[]>([])
  const [done, setDone] = useState(false)
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const query = useListPriceReviews({ reason, page: search.page, pageSize: search.pageSize })
  const rows = (query.data?.items ?? []).filter((r) => selected.includes(r.id))
  const preview = previewOf(rows)
  const refresh = async () => {
    setSelected([])
    await queryClient.invalidateQueries({ queryKey: getListPriceReviewsQueryKey() })
  }

  const columns: ColumnDef<PriceReviewView>[] = [
    {
      id: 'item', header: 'Item',
      cell: ({ row: { original: r } }) => (
        <span className="flex flex-col">
          <span className="font-semibold">{r.itemName}</span>
          <span className="text-xs tabular-nums text-muted-foreground">{r.itemCode}{r.priceListName ? ` · ${r.priceListName}` : ''}</span>
        </span>
      ),
    },
    {
      id: 'reason', header: () => <span className="inline-flex items-center">Motivo<Dica nome="Motivo" texto={DICA_REASON} /></span>,
      cell: ({ row: { original: r } }) => <StatusChip tone={reasonOf(r.reason).tone}>{reasonOf(r.reason).label}</StatusChip>,
    },
    { id: 'list', header: 'Preço atual', meta: { numeric: true }, cell: ({ row: { original: r } }) => r.productId ? money(r.listPrice) : <span className="text-muted-foreground">Sem preço de tabela</span> },
    {
      id: 'suggested', header: () => <span className="inline-flex items-center">Sugerido<Dica nome="Sugerido" texto={DICA_SUGGESTED} /></span>, meta: { numeric: true },
      cell: ({ row: { original: r } }) => {
        const pct = changePct(r.previousSuggestedPrice, r.suggestedPrice)
        return <span className="tabular-nums">{money(r.suggestedPrice)}{pct !== null ? <span className="text-xs text-muted-foreground"> ({pct > 0 ? '+' : ''}{pct.toLocaleString('pt-BR')}%)</span> : null}</span>
      },
    },
    { id: 'minimum', header: 'Mínimo', meta: { numeric: true, secondary: true }, cell: ({ row: { original: r } }) => money(r.minimumPrice) },
    {
      id: 'margin', header: () => <span className="inline-flex items-center">Margem hoje → com o sugerido<Dica nome="Margem" texto={DICA_MARGIN} /></span>, meta: { numeric: true, secondary: true },
      cell: ({ row: { original: r } }) => <span className="tabular-nums">{formatPct(r.marginAtListPrice)} → {formatPct(r.marginAtSuggestedPrice)}</span>,
    },
  ]

  const applyCount = applyItemsOf(rows).length
  const actions = canDecide ? (
    <>
      <ConfirmDialog
        verb="Aplicar" done={doneText('apply', applyCount)} size="lg"
        title={applyCount === 1 ? 'Aplicar o sugerido em 1 preço?' : `Aplicar o sugerido em ${applyCount} preços?`}
        description="O preço da tabela padrão passa a ser o sugerido, numa versão nova da tabela, com histórico por produto. Orçamentos, pedidos e vendas já feitos não mudam."
        preconditions={[{ ok: applyCount > 0, text: 'Marque ao menos um preço com produto na tabela.' }]}
        impact={(
          <dl className="grid grid-cols-2 gap-x-4 gap-y-1 text-sm tabular-nums">
            <dt className="text-muted-foreground">Preços</dt><dd>{preview.count}</dd>
            <dt className="text-muted-foreground">Soma dos preços</dt><dd>{money(preview.currentTotal)} → {money(preview.suggestedTotal)}</dd>
            <dt className="text-muted-foreground">Menor margem</dt><dd>{formatPct(preview.worstMarginBefore)} → {formatPct(preview.worstMarginAfter)}</dd>
          </dl>
        )}
        onReload={refresh}
        onConfirm={async () => {
          await applyPriceReviews({ items: applyItemsOf(rows) })
          await refresh()
          setDone(true)
        }}
        trigger={<button type="button" disabled={applyCount === 0} className="inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">Aplicar sugerido ({applyCount})</button>}
      />
      <ConfirmDialog
        verb="Manter" done={doneText('keep', rows.length)}
        title={rows.length === 1 ? 'Manter 1 preço como está?' : `Manter ${rows.length} preços como estão?`}
        description="A tabela não muda. O item só volta para esta lista se o custo mudar de novo além do limite da política ou o preço ficar abaixo do mínimo."
        preconditions={[{ ok: rows.length > 0, text: 'Marque ao menos um preço.' }]}
        onReload={refresh}
        onConfirm={async () => {
          await keepPriceReviews({ reviewIds: rows.map((r) => r.id) })
          await refresh()
        }}
        trigger={<button type="button" disabled={rows.length === 0} className="inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-50">Manter preço ({rows.length})</button>}
      />
    </>
  ) : null

  return (
    <>
      <PageHeading title="Precificação: Preços a revisar" description="O custo mudou e o preço da tabela pede atenção. Nada muda sozinho: você aplica o sugerido ou mantém o preço." actions={actions} />
      {done ? (
        <NextSteps steps={[{ label: 'Ver as tabelas de preço', onSelect: () => void navigate({ to: '/app/catalogo/tabelas-de-preco' }) }]} onDismiss={() => setDone(false)} />
      ) : null}
      {query.data && (query.data.counts.total ?? 0) > 0 ? (
        <p className="mb-2 text-sm text-muted-foreground tabular-nums">
          {query.data.counts.belowMinimum} abaixo do mínimo · {query.data.counts.belowTarget} com margem abaixo da meta · {query.data.counts.suggestedChanged} com sugerido mudado
        </p>
      ) : null}
      <DataTable
        label="Preços a revisar"
        columns={columns}
        query={query}
        searchable={false}
        getRowId={(r) => r.id}
        filters={[{ key: 'motivo', label: 'Motivo', options: REASONS.map((r) => ({ value: r.value, label: r.label })) }]}
        selectable={canDecide ? { selected, onChange: setSelected, rowLabel: (r) => r.itemName } : undefined}
        rowClassName={(r) => (r.reason === 'BelowMinimum' ? 'border-l-4 border-l-crit' : r.reason === 'BelowTarget' ? 'border-l-4 border-l-warn' : undefined)}
        empty={{
          title: 'Nenhum preço a revisar',
          description: 'Quando o custo de um item mudar (entrada de nota, custo-hora, ficha ou estrutura padrão), os preços que pedirem atenção aparecem aqui.',
          action: <Link to={POLICY_PATH} className="text-sm font-semibold text-primary">Ajustar a política de preço</Link>,
        }}
      />
    </>
  )
}
