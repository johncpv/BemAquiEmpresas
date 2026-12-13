import { useQueryClient } from '@tanstack/react-query'
import { Link, useParams, useSearch } from '@tanstack/react-router'
import { ArrowLeft, CheckCircle2, CircleSlash, FileText, PackageCheck } from 'lucide-react'
import { useMemo, useState } from 'react'
import { completeSalesOrderReturn, discardSalesOrderReturn, getGetSalesOrderReturnsQueryKey, registerSalesOrderReturn, useGetSalesOrderReturns } from '@/api/generated/bemaqui'
import type { OrderReturnCompleted, OrderReturnSaleLine, OrderReturnsView, OrderReturnView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { completeBody, type Decision, effectSummary, LOSS_REASONS, type LossReason, manualItems, missingReason, RETURN_DICAS, RETURNS_ERROR, returnNextStepLabel, type SummaryLine } from './returns'

const qty = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 4 })
const primary = 'min-h-11 rounded-md bg-primary px-4 text-sm font-semibold text-primary-foreground disabled:opacity-50'
const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 text-sm font-semibold disabled:opacity-50'

/** Passo numerado da tela, com o estado em texto e ícone (CA 18). */
function Step({ n, title, done, children }: { n: number; title: string; done?: boolean; children: React.ReactNode }) {
  return (
    <section aria-label={title} className="mb-4 rounded-md border border-border bg-card p-4 text-sm">
      <h2 className="mb-3 flex items-center gap-2 font-semibold">
        <span className="inline-flex size-6 items-center justify-center rounded-full bg-muted tabular-nums">{n}</span>{title}
        {done ? <StatusChip tone="ok"><CheckCircle2 aria-hidden="true" className="mr-1 inline size-3" />Feito</StatusChip> : null}
      </h2>
      {children}
    </section>
  )
}

/** Passo 1 "O que voltou": quantidade por linha, até o que ainda pode voltar; vindo da tarefa do canal, já marcada com o que pode voltar (CA 3). */
export function WhatCameBack({ view, prefill, onRegistered }: { view: OrderReturnsView; prefill: boolean; onRegistered: (r: OrderReturnView) => void }) {
  const [amounts, setAmounts] = useState<Record<string, string>>(() =>
    Object.fromEntries(view.lines.map((l) => [l.saleLineId, prefill && Number(l.returnable) > 0 ? String(Number(l.returnable)) : ''])))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const chosen = view.lines.map((l) => ({ line: l, quantity: Number((amounts[l.saleLineId] ?? '').replace(',', '.')) || 0 })).filter((x) => x.quantity > 0)
  const over = chosen.find((x) => x.quantity > Number(x.line.returnable))
  const submit = async () => {
    setBusy(true)
    setError(null)
    try {
      onRegistered(await registerSalesOrderReturn(view.salesOrderId, { lines: chosen.map((x) => ({ saleLineId: x.line.saleLineId, quantity: x.quantity })) }))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível registrar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Step n={1} title="O que voltou">
      <ul className="space-y-2">
        {view.lines.map((l) => (
          <li key={l.saleLineId} className="grid gap-2 rounded-md border border-border p-3 sm:grid-cols-[1fr_auto] sm:items-center">
            <span>
              <b className="block">{l.description}</b>
              <span className="text-xs text-muted-foreground tabular-nums">Vendido {qty(Number(l.sold))} · já devolvido {qty(Number(l.returned))} · pode voltar {qty(Number(l.returnable))} {l.unitCode}</span>
            </span>
            <label className="flex items-center gap-2">
              <span className="sr-only">Quantidade que voltou de {l.description}</span>
              <input inputMode="decimal" aria-label={`Quantidade que voltou de ${l.description}`} disabled={Number(l.returnable) <= 0} value={amounts[l.saleLineId] ?? ''}
                onChange={(e) => setAmounts({ ...amounts, [l.saleLineId]: e.target.value })} className="min-h-11 w-24 rounded-md border border-border bg-background px-2 text-right tabular-nums" />
            </label>
          </li>
        ))}
      </ul>
      {over ? <p role="alert" className="mt-2 text-crit-ink">{over.line.description}: devolva até {qty(Number(over.line.returnable))} (vendido menos o já devolvido).</p> : null}
      {error ? <p role="alert" className="mt-2 text-crit-ink">{error}</p> : null}
      <p className="mt-3 text-muted-foreground">Continuar guarda a devolução em registro. Nada muda no estoque nem na venda até você confirmar a entrada.</p>
      <button type="button" className={cn(primary, 'mt-3')} disabled={busy || chosen.length === 0 || over != null} onClick={() => void submit()}>Continuar</button>
    </Step>
  )
}

/** Os botões "Volta ao estoque" e "Não volta" (44 px), com o motivo da lista quando não volta. */
function Choice({ label, restock, reason, onChange }: { label: string; restock: boolean; reason: LossReason | null; onChange: (restock: boolean, reason: LossReason | null) => void }) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      <div role="group" aria-label={`Destino de ${label}`} className="flex gap-2">
        <button type="button" aria-pressed={restock} onClick={() => onChange(true, null)} className={cn('min-h-11 rounded-md border px-3 font-semibold', restock ? 'border-primary bg-primary text-primary-foreground' : 'border-border bg-card')}>Volta ao estoque</button>
        <button type="button" aria-pressed={!restock} onClick={() => onChange(false, reason)} className={cn('min-h-11 rounded-md border px-3 font-semibold', !restock ? 'border-crit bg-crit-soft text-crit-ink' : 'border-border bg-card')}>Não volta</button>
      </div>
      {!restock ? (
        <select aria-label={`Motivo de não volta de ${label}`} value={reason ?? ''} onChange={(e) => onChange(false, (e.target.value || null) as LossReason | null)} className="min-h-11 rounded-md border border-border bg-background px-2">
          <option value="">Escolha o motivo</option>
          {LOSS_REASONS.map((r) => <option key={r.code} value={r.code}>{r.label}</option>)}
        </select>
      ) : null}
    </div>
  )
}

/** Passo 2 "Estoque": destino por linha (e por componente no kit), local de destino e o resumo antes de "Dar entrada" (CA 7 a 10). */
export function StockStep({ view, open, onDone }: { view: OrderReturnsView; open: OrderReturnView; onDone: (r: OrderReturnCompleted) => void }) {
  const byLine = useMemo(() => new Map(view.lines.map((l) => [l.saleLineId, l])), [view.lines])
  const lines: SummaryLine[] = open.lines.map((l) => {
    const sale = byLine.get(l.saleLineId) as OrderReturnSaleLine | undefined
    return {
      saleLineId: l.saleLineId, description: l.description, quantity: Number(l.quantity), handling: sale?.stockHandling,
      kit: sale?.kit?.map((c) => ({ itemId: c.itemId, description: c.description, quantityPerKit: Number(c.quantityPerKit), handling: c.stockHandling })) ?? null,
    }
  })
  const manual = view.withoutStockMovement ? [] : manualItems(lines)
  const [decisions, setDecisions] = useState<Record<string, Decision>>(() => Object.fromEntries(lines.map((l) => [l.saleLineId, { restock: true, lossReason: null, note: '' }])))
  const [locationId, setLocationId] = useState<string>(view.defaultLocationId ?? '')
  const location = view.locations.find((l) => l.id === locationId)
  const set = (id: string, patch: Partial<Decision>) => setDecisions({ ...decisions, [id]: { ...decisions[id], ...patch } })
  const missing = view.withoutStockMovement ? null : !location ? 'Escolha o local de estoque.' : missingReason(lines, decisions)
  const summary = view.withoutStockMovement ? 'A mercadoria não volta para o seu estoque por aqui: a devolução só reduz a venda.' : effectSummary(lines, decisions, location?.name ?? '—')
  const verb = view.withoutStockMovement ? 'Concluir devolução' : 'Dar entrada'
  const done = view.withoutStockMovement ? 'Devolução registrada' : 'Entrada feita'

  return (
    <Step n={2} title="Estoque">
      {view.withoutStockMovement ? <p role="status" className="mb-3 rounded-md bg-muted px-3 py-2">{view.withoutStockNotice}</p> : (
        <>
          <label className="mb-3 block">
            <span className="block text-muted-foreground">Local de destino<Dica nome="Local de destino" texto={RETURN_DICAS.local} /></span>
            <select aria-label="Local de destino" value={locationId} onChange={(e) => setLocationId(e.target.value)} className="min-h-11 w-full rounded-md border border-border bg-background px-2 sm:w-auto">
              <option value="">Escolha o local</option>
              {view.locations.map((l) => <option key={l.id} value={l.id}>{l.name}{l.isOrderLocation ? ' (local do pedido)' : ''}</option>)}
            </select>
          </label>
          <p className="mb-2 text-muted-foreground">Para cada item, escolha <b>Volta ao estoque</b> ou <b>Não volta</b><Dica nome="Não volta" texto={RETURN_DICAS.naoVolta} />.</p>
          <ul className="space-y-2">
            {lines.map((l) => {
              const d = decisions[l.saleLineId]
              const kit = l.kit ?? null
              return (
                <li key={l.saleLineId} className="space-y-2 rounded-md border border-border p-3">
                  <b className="block">{l.description} <span className="font-normal tabular-nums">({qty(l.quantity)})</span></b>
                  {kit && kit.length > 0 ? (
                    <ul className="space-y-2" aria-label={`Componentes de ${l.description}`}>
                      {kit.map((c) => {
                        const comp = d.components?.[c.itemId] ?? { restock: true, lossReason: null }
                        return (
                          <li key={c.itemId} className="space-y-1">
                            <span className="text-muted-foreground tabular-nums">{c.description} · {qty(Number(c.quantityPerKit) * l.quantity)}</span>
                            <Choice label={c.description} restock={comp.restock} reason={comp.lossReason}
                              onChange={(restock, lossReason) => set(l.saleLineId, { components: { ...(d.components ?? {}), [c.itemId]: { restock, lossReason } } })} />
                          </li>
                        )
                      })}
                    </ul>
                  ) : <Choice label={l.description} restock={d.restock} reason={d.lossReason} onChange={(restock, lossReason) => set(l.saleLineId, { restock, lossReason })} />}
                  <label className="block">
                    <span className="sr-only">Observação de {l.description}</span>
                    <input aria-label={`Observação de ${l.description}`} maxLength={100} placeholder="Observação (opcional, até 100 caracteres)" value={d.note}
                      onChange={(e) => set(l.saleLineId, { note: e.target.value })} className="min-h-11 w-full rounded-md border border-border bg-background px-2" />
                  </label>
                </li>
              )
            })}
          </ul>
        </>
      )}
      {manual.length > 0 ? (
        <p role="note" className="mt-3 rounded-md bg-warn-soft px-3 py-2 text-warn-ink">
          Ficam para o estoquista lançar pelo Estoque (lote ou série): {manual.join(', ')}. Esta devolução não dá entrada neles.
        </p>
      ) : null}
      <p role="status" className="mt-3 rounded-md border border-border bg-muted px-3 py-2 font-semibold">{summary}</p>
      <p className="mt-2 text-muted-foreground">Reembolso pelo canal<Dica nome="Reembolso pelo canal" texto={RETURN_DICAS.reembolso} />: {view.refundNotice}</p>
      {missing ? <p className="mt-2 text-warn-ink">{missing}</p> : null}
      <div className="mt-3 flex flex-wrap gap-2">
        <ConfirmDialog verb={verb} done={done} title={`${verb}?`} description={summary}
          trigger={<button type="button" className={primary} disabled={missing != null}>{verb}</button>}
          onConfirm={async () => onDone(await completeSalesOrderReturn(view.salesOrderId, open.id, view.withoutStockMovement ? { locationId: null, lines: [] } : completeBody(locationId, lines, decisions)))} />
        <DiscardButton orderId={view.salesOrderId} returnId={open.id} />
      </div>
    </Step>
  )
}

function DiscardButton({ orderId, returnId }: { orderId: string; returnId: string }) {
  const client = useQueryClient()
  return (
    <ConfirmDialog verb="Descartar" done="Descartada" title="Descartar a devolução em registro?" description="Nada mudou no estoque nem na venda. Você pode registrar outra depois."
      trigger={<button type="button" className={secondary}>Descartar</button>}
      onConfirm={async () => {
        await discardSalesOrderReturn(orderId, returnId)
        await client.invalidateQueries({ queryKey: getGetSalesOrderReturnsQueryKey(orderId) })
      }} />
  )
}

/** Passo 3 "Nota de devolução" (CA 13): só com nota autorizada e depois de uma entrada concluída; leva ao Fiscal, nunca emite aqui. */
export function InvoiceStep({ view }: { view: OrderReturnsView }) {
  if (!view.invoice.required || view.returns.length === 0) return null
  return (
    <Step n={3} title="Nota de devolução">
      <p className="mb-2 flex items-center gap-2"><FileText aria-hidden="true" className="size-4" /><StatusChip tone="warn">{view.invoice.label}</StatusChip></p>
      <p className="mb-3 text-muted-foreground">A venda tem nota autorizada. A nota de devolução é emitida no Fiscal, à parte da entrada no estoque: confira lá se ela já foi emitida.</p>
      {view.invoice.canIssue && view.invoice.saleInvoiceId
        ? <Link to={'/app/fiscal/saida/$id' as never} params={{ id: view.invoice.saleInvoiceId } as never} className={secondary + ' inline-flex items-center'}>Abrir no Fiscal</Link>
        : <p className="text-muted-foreground">Avise quem cuida do fiscal para emitir a nota de devolução.</p>}
    </Step>
  )
}

/**
 * MKT-00k2: "Registrar devolução" (<c>/app/loja/pedidos/$id/devolucao</c>): passos "O que voltou", "Estoque" e "Nota de devolução", o resumo do efeito antes de
 * cada confirmação, estados de carregando, vazio (venda que não se devolve aqui) e erro; feita a entrada, o próximo passo.
 */
export function OrderReturnPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const search = useSearch({ strict: false }) as { ocorrencia?: string }
  const query = useGetSalesOrderReturns(id)
  const client = useQueryClient()
  const canApprove = useCan('sales.approve')
  const [completed, setCompleted] = useState<OrderReturnCompleted | null>(null)
  // A devolução em registro vem do servidor; a ação local vale até a próxima leitura (quando o objeto do servidor muda, ela cai).
  const [local, setLocal] = useState<{ base: OrderReturnView | null | undefined; value: OrderReturnView | null } | null>(null)
  const serverOpen = query.data?.open
  const open = local && local.base === serverOpen ? local.value : (serverOpen ?? null)
  const setOpen = (value: OrderReturnView | null) => setLocal({ base: serverOpen, value })
  const back = <Link to="/app/loja/pedidos/$id" params={{ id }} className="inline-flex items-center gap-1 text-sm font-semibold text-primary"><ArrowLeft aria-hidden="true" className="size-4" />Pedido</Link>
  if (query.isPending) return <><PageHeading title="Registrar devolução" />{back}<Skeleton className="mt-4 h-24" /><Skeleton className="mt-3 h-48" /></>
  if (query.isError || !query.data) {
    return <><PageHeading title="Registrar devolução" />{back}<ErrorState className="mt-4" title={RETURNS_ERROR} message="Tente de novo em instantes." onRetry={() => void query.refetch()} /></>
  }

  const view = query.data
  const refresh = () => void client.invalidateQueries({ queryKey: getGetSalesOrderReturnsQueryKey(id) })
  const finish = (result: OrderReturnCompleted) => {
    notifySuccess(result.message)
    setCompleted(result)
    setOpen(null)
    refresh()
  }

  return (
    <div>
      <PageHeading title="Registrar devolução" description={`Pedido ${view.orderNumber}${view.saleNumber ? ` · venda ${view.saleNumber}` : ''}`} />
      {back}
      <div className="mt-4">
        {!view.available ? (
          <EmptyState title={view.unavailableReason ?? 'Esta venda não se devolve por aqui.'} action={<Link to="/app/loja/pedidos/$id" params={{ id }} className={secondary + ' inline-flex items-center'}>Ver o pedido</Link>} />
        ) : !canApprove ? (
          <EmptyState title="Registrar devolução pede a permissão de aprovar em Vendas." description="Peça a quem aprova em Vendas para registrar a devolução." />
        ) : completed ? (
          <section role="status" className="rounded-md border border-ok-soft bg-card p-4 text-sm">
            <p className="mb-1 flex items-center gap-2 font-semibold"><PackageCheck aria-hidden="true" className="size-5" />{completed.message}</p>
            <p className="mb-3">{completed.return.effectSummary}</p>
            <p className="mb-3 text-muted-foreground">{view.refundNotice}</p>
            {completed.nextStep === 'issue_return_invoice' && view.invoice.saleInvoiceId
              ? <Link to={'/app/fiscal/saida/$id' as never} params={{ id: view.invoice.saleInvoiceId } as never} className={primary + ' inline-flex items-center'}>{returnNextStepLabel(completed.nextStep)}</Link>
              : <Link to={'/app/canais/repasses' as never} className={primary + ' inline-flex items-center'}>{returnNextStepLabel(completed.nextStep === 'issue_return_invoice' ? 'view_payouts' : completed.nextStep)}</Link>}
          </section>
        ) : open ? (
          <>
            <Step n={1} title="O que voltou" done>
              <ul className="space-y-1">{open.lines.map((l) => <li key={l.id} className="tabular-nums">{l.description}: {qty(Number(l.quantity))} · <Money value={Number(l.amount)} /></li>)}</ul>
            </Step>
            <StockStep view={view} open={open} onDone={finish} />
          </>
        ) : view.lines.every((l) => Number(l.returnable) <= 0) ? (
          <EmptyState title="Tudo desta venda já voltou." description="Não há mais o que devolver neste pedido." action={<CircleSlash aria-hidden="true" className="size-5" />} />
        ) : (
          <WhatCameBack view={view} prefill={search.ocorrencia != null} onRegistered={(r) => { setOpen(r); refresh() }} />
        )}
        {view.available ? <InvoiceStep view={view} /> : null}
      </div>
    </div>
  )
}

