import { useEffect, useState } from 'react'
import { applyChannelLinkSuggestions, previewChannelLinkSuggestions, undoChannelLinkBatch } from '@/api/generated/bemaqui'
import type { LinkBatchResult, SuggestionPreviewDto, SuggestionPreviewRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { batchMessage, LINK_DICAS, linkVerb, markAll, NEAR_LABEL, preselected } from './links'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * "Vincular sugestões" (MKT-00e2 CA 7 a 9): a prévia com anúncio, produto sugerido e motivo; as exatas já marcadas, "Quase igual: confira" desmarcada, conflito
 * sem caixa. "Vincular N anúncios" confirma; o resultado vai para o `aria-live`, com os que não puderam e o motivo; "Desfazer" vale até o prazo do servidor.
 */
export function LinkBatchPanel({ accountId, open, onOpenChange, onChanged, onShowUnlinked }: {
  accountId: string
  open: boolean
  onOpenChange: (open: boolean) => void
  onChanged: () => void
  onShowUnlinked: () => void
}) {
  return (
    <SidePanel open={open} onOpenChange={onOpenChange} title="Vincular sugestões" description="Confira cada sugestão. Só o vínculo confirmado vale.">
      {open ? <BatchBody accountId={accountId} onChanged={onChanged} onShowUnlinked={onShowUnlinked} /> : null}
    </SidePanel>
  )
}

type Load = { state: 'loading' } | { state: 'error'; message: string } | { state: 'ready'; data: SuggestionPreviewDto }

function BatchBody({ accountId, onChanged, onShowUnlinked }: { accountId: string; onChanged: () => void; onShowUnlinked: () => void }) {
  const [load, setLoad] = useState<Load>({ state: 'loading' })
  const [marked, setMarked] = useState<Set<string>>(new Set())
  const [saving, setSaving] = useState(false)
  const [result, setResult] = useState<LinkBatchResult | null>(null)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    let alive = true
    previewChannelLinkSuggestions(accountId)
      .then((data) => { if (alive) { setLoad({ state: 'ready', data }); setMarked(preselected(data.rows)) } })
      .catch((e: unknown) => { if (alive) setLoad({ state: 'error', message: e instanceof ApiError ? e.message : 'Tente de novo.' }) })
    return () => { alive = false }
  }, [accountId, attempt])

  if (result) return <BatchResult accountId={accountId} result={result} onUndone={() => { setResult(null); setLoad({ state: 'loading' }); setAttempt((n) => n + 1); onChanged() }} onShowUnlinked={onShowUnlinked} />
  if (load.state === 'loading') return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10" /><Skeleton className="h-14" /><Skeleton className="h-14" /></div>
  if (load.state === 'error') return <ErrorState title="Não foi possível carregar as sugestões" message={load.message} onRetry={() => { setLoad({ state: 'loading' }); setAttempt((n) => n + 1) }} />
  const { rows, maxBatchItems } = load.data
  if (rows.length === 0) return <EmptyState title="Nenhuma sugestão para conferir." description="Vincule à mão pela aba Sem vínculo ou use a planilha." />

  const toggle = (id: string) => setMarked((current) => {
    const next = new Set(current)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    return next
  })
  const over = marked.size > maxBatchItems
  const apply = async () => {
    setSaving(true)
    try {
      const linkIds = [...marked]
      const versions = linkIds.map((id) => rows.find((r) => r.linkId === id)?.version ?? 0)
      const done = await applyChannelLinkSuggestions(accountId, { linkIds, versions })
      setResult(done)
      onChanged()
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        // As sugestões mudaram depois da prévia: nada foi gravado; a prévia é refeita para conferir de novo.
        notifyError('As sugestões mudaram depois da prévia. Conferimos de novo: veja a lista atualizada.')
        setLoad({ state: 'loading' })
        setAttempt((n) => n + 1)
        return
      }
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível vincular. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className="space-y-3">
      <p className="text-sm text-muted-foreground">
        <span className="tabular-nums">{load.data.exact}</span> exatas · <span className="tabular-nums">{load.data.near}</span> para conferir · <span className="tabular-nums">{load.data.conflicts}</span> com conflito
      </p>
      <div className="flex flex-wrap gap-2">
        <button type="button" className={secondary} onClick={() => setMarked(markAll(rows))}>Marcar todas</button>
        <button type="button" className={secondary} onClick={() => setMarked(new Set())}>Desmarcar todas</button>
      </div>
      <ul aria-label="Sugestões de vínculo" className="space-y-2">
        {rows.map((r) => <SuggestionRow key={r.linkId ?? `${r.listingId}:${r.variationId ?? ''}`} row={r} checked={!!r.linkId && marked.has(r.linkId)} onToggle={toggle} />)}
      </ul>
      {over ? <p role="alert" className="text-sm text-crit-ink">Marque até {maxBatchItems} anúncios por vez.</p> : null}
      <button type="button" className={primary} disabled={marked.size === 0 || over || saving} onClick={() => void apply()}>{linkVerb(marked.size)}</button>
    </div>
  )
}

function SuggestionRow({ row, checked, onToggle }: { row: SuggestionPreviewRow; checked: boolean; onToggle: (id: string) => void }) {
  const near = row.source === 'SkuNormalized'
  const body = (
    <div className="min-w-0 space-y-0.5 text-sm">
      <p className="font-semibold">{row.title}{row.variationLabel ? <span className="font-normal text-muted-foreground"> · {row.variationLabel}</span> : null}</p>
      <p>
        SKU do anúncio <b className="tabular-nums">{row.listingSku ?? '—'}</b>
        {row.productCode ? <> → produto <b className="tabular-nums">{row.productCode}</b> {row.productName}</> : null}
      </p>
      {row.conflict
        ? <StatusChip tone="warn">{row.conflict}</StatusChip>
        : near ? <span className="inline-flex items-center"><StatusChip tone="warn">{NEAR_LABEL}</StatusChip><Dica nome={NEAR_LABEL} texto={LINK_DICAS.quaseIgual} /></span>
          : <StatusChip tone="ok">{row.reason}</StatusChip>}
    </div>
  )
  if (!row.linkId || row.conflict) return <li className="rounded-md border border-dashed border-border p-3">{body}</li>
  return (
    <li className="rounded-md border border-border p-3">
      <label className="flex min-h-11 items-start gap-3">
        <input type="checkbox" className="mt-1 size-5" checked={checked} onChange={() => onToggle(row.linkId!)} />
        {body}
      </label>
    </li>
  )
}

/** Resultado do lote: anúncio em `aria-live`, os que não puderam e o motivo, "Desfazer" até o prazo e o próximo passo (CA 8, 9 e 22). */
export function BatchResult({ accountId, result, onUndone, onShowUnlinked }: { accountId: string; result: LinkBatchResult; onUndone: () => void; onShowUnlinked: () => void }) {
  const [undoing, setUndoing] = useState(false)
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (!result.undoUntil) return
    const timer = window.setInterval(() => setNow(Date.now()), 15000)
    return () => window.clearInterval(timer)
  }, [result.undoUntil])
  const canUndo = !!result.batchId && !!result.undoUntil && new Date(result.undoUntil).getTime() > now
  const undo = async () => {
    setUndoing(true)
    try {
      const done = await undoChannelLinkBatch(accountId, result.batchId!)
      notifySuccess(done.reverted === 1 ? '1 vínculo desfeito' : `${done.reverted} vínculos desfeitos`)
      onUndone()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível desfazer. Tente de novo.')
    } finally {
      setUndoing(false)
    }
  }
  return (
    <div className="space-y-3">
      <p role="status" aria-live="polite" className="rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">{batchMessage(result.linked, result.failed.length)}</p>
      {result.failed.length > 0 ? (
        <ul aria-label="Não puderam ser vinculados" className="space-y-1 text-sm">
          {result.failed.map((f) => <li key={`${f.listingId}:${f.variationId ?? ''}`}><b>{f.title || 'Anúncio'}</b>: {f.reason}</li>)}
        </ul>
      ) : null}
      <div className="flex flex-wrap gap-2">
        {canUndo ? <button type="button" className={secondary} disabled={undoing} onClick={() => void undo()}>Desfazer</button> : null}
        <button type="button" className={primary} onClick={onShowUnlinked}>Ver anúncios sem vínculo</button>
      </div>
    </div>
  )
}
