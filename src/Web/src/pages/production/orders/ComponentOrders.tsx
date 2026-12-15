import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import {
  generateComponentOrders, getListComponentOrdersQueryKey, getListFabricationOrdersQueryKey, useListComponentOrders, usePreviewComponentOrders,
} from '@/api/generated/bemaqui'
import type { ComponentOrderCandidate, ComponentOrderGenerated, ComponentOrderRow } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { COMPONENT_DICAS, generateVerb, initialQuantities, isOpenOrder, parentLabel, qty, selection } from './component-orders'
import { FABRICATION_STATUS } from './fabrication'

const secondary = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'
const link = 'font-semibold text-primary tabular-nums hover:underline'

function Candidate({ line, value, onChange }: { line: ComponentOrderCandidate; value: string; onChange: (v: string) => void }) {
  const id = `conjunto-${line.bomLineId}`
  return (
    <li className="grid gap-2 rounded-md border border-border p-3 text-sm sm:grid-cols-[1fr_auto]">
      <div className="min-w-0">
        <p className="font-semibold">{line.itemName} <span className="font-normal tabular-nums text-muted-foreground">{line.itemCode}</span></p>
        <p className="tabular-nums text-muted-foreground">
          Necessidade {qty(line.required)} {line.unitCode} · disponível {qty(line.available)} · falta {qty(line.shortage)}
        </p>
        {line.existingOrders.length > 0 ? (
          <p className="tabular-nums">Já em OS do conjunto: {line.existingOrders.map((o) => `${o.number} (${qty(o.quantity)})`).join(', ')}</p>
        ) : null}
        {!line.hasStandardStructure ? <p className="text-xs text-warn-ink">Sem estrutura padrão liberada: a BOM da OS do conjunto começa vazia.</p> : null}
      </div>
      <label htmlFor={id} className="space-y-1 text-sm font-medium">
        <span className="inline-flex items-center">Quantidade<Dica nome="Quantidade sugerida" texto={COMPONENT_DICAS.sugerida} /></span>
        <input id={id} inputMode="decimal" value={value} onChange={(e) => onChange(e.target.value)} placeholder="0" className={`${inputClass} w-32 tabular-nums`} />
        <span className="block text-xs font-normal text-muted-foreground tabular-nums">Até {qty(line.maxQuantity)} {line.unitCode}</span>
      </label>
    </li>
  )
}

/**
 * "Gerar OS dos conjuntos" (CFG-05b B-1, B-2, B-4 e B-11): a prévia das linhas de item fabricado da BOM liberada, com a quantidade sugerida e o
 * limite; o verbo diz quantas OS nascem. Com OS do conjunto já aberta para o item, o servidor recusa (409) e o diálogo oferece "Gerar o complemento".
 */
export function GenerateComponentOrdersDialog({ orderId, orderNumber, open, onOpenChange, itemId, onDone }: {
  orderId: string; orderNumber: string; open: boolean; onOpenChange: (open: boolean) => void; itemId?: string; onDone: (result: ComponentOrderGenerated) => Promise<void>
}) {
  const preview = usePreviewComponentOrders(orderId, { query: { enabled: open } })
  const { options, renew } = useIdempotencyKey()
  const [quantities, setQuantities] = useState<Record<string, string>>({})
  const [seeded, setSeeded] = useState(false)
  const lines = preview.data?.lines ?? []
  if (open && !seeded && preview.data) {
    setQuantities(initialQuantities(lines, itemId))
    setSeeded(true)
  }
  const { chosen, over } = selection(lines, quantities)
  const send = async (complement: boolean) => {
    const result = await generateComponentOrders(orderId, { lines: chosen.map((c) => ({ bomLineId: c.line.bomLineId, quantity: c.quantity })), complement }, options)
    renew()
    await onDone(result)
  }
  const unit = (bomLineId: string) => lines.find((l) => l.bomLineId === bomLineId)?.unitCode ?? ''
  return (
    <ConfirmDialog size="lg" verb={generateVerb(chosen.length)} done="OS geradas" title={`Gerar as OS dos conjuntos da ${orderNumber}`} open={open}
      onOpenChange={(o) => { if (!o) setSeeded(false); onOpenChange(o) }}
      description="Cada conjunto vira uma OS de fabricação no mesmo projeto, ligada a esta OS. A BOM da OS do conjunto não é liberada sozinha."
      preconditions={[
        { ok: preview.data?.bomReleased !== false, text: 'Libere a BOM desta OS antes de gerar as OS dos conjuntos.' },
        { ok: chosen.length > 0, text: 'Informe a quantidade de ao menos um conjunto.' },
        ...over.map((c) => ({ ok: false, text: `${c.line.itemName}: informe até ${qty(c.line.maxQuantity)} ${unit(c.line.bomLineId)}.` })),
      ]}
      recovery={{ verb: 'Gerar o complemento', done: 'Complemento gerado', when: (code) => code === 'component_order_exists', onSelect: () => send(true) }}
      onConfirm={() => send(false)}>
      {preview.isPending ? <Skeleton className="mt-3 h-32" /> : preview.isError ? (
        <ErrorState title="Não foi possível carregar a prévia." message="Feche e abra de novo. Se continuar, confira se a OS ainda está aberta." onRetry={() => preview.refetch()} />
      ) : lines.length === 0 ? (
        <EmptyState title="Esta BOM não tem itens fabricados." description="Marque o item como Fabricado em Estoque, Itens (Como é suprido) para ele aparecer aqui." />
      ) : (
        <ul className="mt-3 space-y-2" aria-label="Conjuntos da BOM">
          {lines.map((l) => <Candidate key={l.bomLineId} line={l} value={quantities[l.bomLineId] ?? ''} onChange={(v) => setQuantities((q) => ({ ...q, [l.bomLineId]: v }))} />)}
        </ul>
      )}
    </ConfirmDialog>
  )
}

function Row({ row }: { row: ComponentOrderRow }) {
  const status = FABRICATION_STATUS[row.status]
  return (
    <li className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-3 text-sm">
      <span className="min-w-0">
        <Link to={'/app/producao/os/$id' as never} params={{ id: row.id } as never} className={link}>{row.number}</Link>
        <span className="ml-2">{row.productName ?? 'Conjunto'}</span>
        <span className="ml-2 tabular-nums text-muted-foreground">Qtd. {qty(row.quantity)}</span>
        {row.currentStepName ? <span className="block text-xs text-muted-foreground">Etapa atual: {row.currentStepName}</span> : null}
        {row.forecastEnd ? (
          <span className={row.lateForParent ? 'block text-xs font-semibold text-warn-ink tabular-nums' : 'block text-xs text-muted-foreground tabular-nums'}>
            Fim previsto {formatDate(row.forecastEnd)}{row.lateForParent ? ' · passa do início da montagem desta OS' : ''}
          </span>
        ) : row.noForecastReason && isOpenOrder(row.status) ? <span className="block text-xs font-semibold text-warn-ink">{row.noForecastReason}</span> : null}
      </span>
      <StatusChip tone={status?.tone ?? 'neutral'}>{status?.label ?? row.status}</StatusChip>
    </li>
  )
}

/**
 * Bloco "OS dos conjuntos" no detalhe da OS (CFG-05b B-5, B-10 e B-12): na OS de origem, as OS dos conjuntos com situação, etapa e previsão, e
 * "Gerar OS dos conjuntos" só quando a BOM liberada tem item fabricado; na OS do conjunto, de qual OS ela é. Depois de gerar, o próximo passo é
 * abrir a BOM da OS gerada.
 */
export function ComponentOrdersBlock({ orderId, orderNumber, closed, initialItemId }: { orderId: string; orderNumber: string; closed: boolean; initialItemId?: string }) {
  const canCreate = useCan('production.create')
  const navigate = useNavigate()
  const client = useQueryClient()
  const query = useListComponentOrders(orderId)
  const [open, setOpen] = useState(!!initialItemId)
  const [generated, setGenerated] = useState<ComponentOrderGenerated | null>(null)
  if (query.isPending) return <Skeleton className="mb-4 h-16" />
  if (query.isError) return <div className="mb-4"><ErrorState title="Não foi possível carregar as OS dos conjuntos." onRetry={() => query.refetch()} /></div>
  const view = query.data
  const parent = view.parentOrderId && view.parentOrderNumber ? (
    <p role="note" className="mb-4 flex flex-wrap items-center gap-1 rounded-md border border-border bg-muted px-3 py-2 text-sm">
      <span className="inline-flex items-center">OS do conjunto<Dica nome="OS do conjunto" texto={COMPONENT_DICAS.conjunto} /></span>
      <span>·</span>
      <Link to={'/app/producao/os/$id' as never} params={{ id: view.parentOrderId } as never} className={link}>{parentLabel(view.parentOrderNumber)}</Link>
    </p>
  ) : null
  const canGenerate = canCreate && !closed && view.bomReleased && view.fabricatedLines > 0
  if (view.orders.length === 0 && !canGenerate) return parent
  const first = generated?.orders[0]
  return (
    <>
      {parent}
      {generated && first ? (
        <div className="mb-4"><NextSteps onDismiss={() => setGenerated(null)} steps={[
          { label: `Abrir a BOM da ${first.number}`, onSelect: () => void navigate({ to: '/app/producao/os/$id', params: { id: first.id }, search: { aba: 'bom' } } as never) },
          { label: 'Ver no Kanban', onSelect: () => void navigate({ to: '/app/producao/kanban' } as never) },
        ]} /></div>
      ) : null}
      <section aria-labelledby="os-conjuntos" className="mb-4 rounded-md border border-border bg-card p-3">
        <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
          <h2 id="os-conjuntos" className="inline-flex items-center text-sm font-semibold">
            OS dos conjuntos<Dica nome="OS do conjunto" texto={COMPONENT_DICAS.conjunto} />
            {view.openOrders > 0 ? <span className="ml-2 font-normal tabular-nums text-muted-foreground">{view.openOrders} abertas</span> : null}
          </h2>
          {canGenerate ? <button type="button" className={secondary} onClick={() => setOpen(true)}>Gerar OS dos conjuntos</button> : null}
        </div>
        {view.orders.length === 0 ? (
          <p className="text-sm text-muted-foreground">Nenhuma OS de conjunto ainda. A BOM liberada tem {view.fabricatedLines === 1 ? '1 item fabricado' : `${view.fabricatedLines} itens fabricados`}.</p>
        ) : (
          <>
            <ul className="space-y-2">{view.orders.map((r) => <Row key={r.id} row={r} />)}</ul>
            {view.openOrders > 0 ? <p className="mt-2 inline-flex items-center text-xs text-muted-foreground">Esta OS entra no plano depois das OS dos conjuntos.<Dica nome="Precedência" texto={COMPONENT_DICAS.precedencia} /></p> : null}
          </>
        )}
      </section>
      {canGenerate ? (
        <GenerateComponentOrdersDialog orderId={orderId} orderNumber={orderNumber} open={open} onOpenChange={setOpen} itemId={initialItemId}
          onDone={async (result) => {
            setGenerated(result)
            await client.invalidateQueries({ queryKey: getListComponentOrdersQueryKey(orderId) })
            await client.invalidateQueries({ queryKey: getListFabricationOrdersQueryKey() })
          }} />
      ) : null}
    </>
  )
}
