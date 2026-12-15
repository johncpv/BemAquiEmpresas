import { CheckCircle2, XCircle } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import type { ProductionReleaseView } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { isReleased, releaseState } from '@/lib/production-release'

type Query = { isPending: boolean; isError: boolean; data?: ProductionReleaseView; refetch: () => unknown }

export type ReleaseTexts = {
  /** Título do bloco ("Cobrança real", "Emissão com valor fiscal"). */
  title: string
  dica: string
  /** Rótulo do botão e do diálogo ("Pedir liberação da cobrança real"). */
  verb: string
  dialog: string
  loadError: string
  pending: (r: ProductionReleaseView) => string
  /** O que vale com a liberação, e o próximo passo quando houver. */
  released: ReactNode
}

/**
 * Bloco da liberação (LIB-01 e LIB-02; ADR 0064): situação, pré-condições de agora uma a uma, e o pedido do Proprietário com a ciência e o 2FA de novo
 * (o servidor pede; o diálogo do 2FA abre sozinho). Quem não é Proprietário vê a situação e quem pede.
 */
export function ReleaseBlock({ query, texts, onRequest, className }: { query: Query; texts: ReleaseTexts; onRequest: () => Promise<void>; className?: string }) {
  const [aware, setAware] = useState(false)

  if (query.isPending) return <Skeleton className={`h-40 ${className ?? ''}`} />
  if (query.isError || !query.data) return <div className={className}><ErrorState title={texts.loadError} onRetry={() => void query.refetch()} /></div>

  const r = query.data
  const chip = releaseState(r.state)
  const released = isReleased(r.state)
  const pending = r.state === 'Pending'
  const showChecks = !released && !pending

  return (
    <section aria-label={texts.title} className={`space-y-3 rounded-md border border-border bg-card p-4 ${className ?? ''}`}>
      <h2 className="flex items-center text-sm font-semibold uppercase tracking-wide text-muted-foreground">{texts.title}<Dica texto={texts.dica} nome={texts.title} /></h2>
      <p className="flex flex-wrap items-center gap-2 text-sm"><StatusChip tone={chip.tone}>{chip.label}</StatusChip>
        {r.number ? <span className="tabular-nums text-muted-foreground">Pedido nº {r.number}{r.requestedAt ? ` · ${formatDateTime(r.requestedAt)}` : ''}{r.requestedByName ? ` por ${r.requestedByName}` : ''}</span> : null}
      </p>
      {r.notice ? <p role="status" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">{r.notice}</p> : null}
      {r.reason ? <p className="text-sm"><span className="text-muted-foreground">Motivo: </span>{r.reason}</p> : null}
      {pending ? <p className="text-sm text-muted-foreground">{texts.pending(r)}</p> : null}
      {released ? texts.released : null}
      {showChecks ? (
        <ul aria-label="Pré-condições" className="space-y-1 text-sm">
          {r.checks.map((c) => (
            <li key={c.code} className="flex gap-2">
              {c.ok ? <CheckCircle2 aria-hidden className="mt-0.5 size-4 shrink-0 text-ok" /> : <XCircle aria-hidden className="mt-0.5 size-4 shrink-0 text-crit" />}
              <span><span className="sr-only">{c.ok ? 'Atendida: ' : 'Falta: '}</span>{c.label}{c.detail ? <span className="block text-muted-foreground">{c.detail}</span> : null}</span>
            </li>
          ))}
        </ul>
      ) : null}
      {showChecks && !r.isOwner ? <p className="text-sm text-muted-foreground">Quem pede a liberação é uma pessoa do grupo Proprietário.</p> : null}
      {showChecks && r.canRequest ? (
        <ConfirmDialog
          verb={texts.verb}
          done="Pedido enviado ao BemAqui"
          title={texts.verb + '?'}
          description={texts.dialog}
          onOpen={() => setAware(false)}
          preconditions={[{ ok: aware, text: 'Marque a ciência.' }]}
          onConfirm={onRequest}
          trigger={<button type="button" disabled={!r.ready} className="min-h-11 rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground disabled:opacity-60">{texts.verb}</button>}
        >
          <label className="flex items-start gap-2 text-sm">
            <input type="checkbox" checked={aware} onChange={(e) => setAware(e.target.checked)} className="mt-1 size-4" />
            <span>{r.acknowledgement}</span>
          </label>
        </ConfirmDialog>
      ) : null}
      {showChecks && r.canRequest && !r.ready ? <p className="text-sm text-muted-foreground">Resolva o que falta acima para pedir.</p> : null}
    </section>
  )
}
