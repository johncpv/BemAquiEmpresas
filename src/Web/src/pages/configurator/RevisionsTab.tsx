import { useState } from 'react'
import { useCompareConfiguratorRevisions } from '@/api/generated/bemaqui'
import type { ComparisonChange, ConfiguratorDetail } from '@/api/generated/model'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { NextSteps } from '@/components/ui/next-steps'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, btnPrimary } from './fields'
import { countsText, previousRevision } from './revisions'

export interface CompareRequest {
  from: string
  to: string
}

const KIND_TEXT: Record<string, { label: string; tone: 'ok' | 'crit' | 'info' }> = {
  added: { label: 'Entrou', tone: 'ok' },
  removed: { label: 'Saiu', tone: 'crit' },
  changed: { label: 'Mudou', tone: 'info' },
}

const STATUS_TEXT: Record<string, string> = { Draft: 'Rascunho', Released: 'Liberada', Superseded: 'Substituída' }

/** O resultado da comparação (CFG-02d CA 10 e 15): carregando, erro com saída, vazio ("nada mudou") e as seções com cada mudança em frase. */
export function CompareResult({ request, detail, draftId, onGo, onSimulate, onRelease }: {
  request: CompareRequest
  detail: ConfiguratorDetail
  draftId: string | null
  onGo: (element: string, id: string | null) => void
  onSimulate: () => void
  onRelease: (() => void) | null
}) {
  const query = useCompareConfiguratorRevisions(detail.id, { from: request.from, to: request.to })
  if (query.isPending) return <div aria-busy="true" className="space-y-2"><Skeleton className="h-8" /><Skeleton className="h-32" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="Não foi possível comparar as revisões." message="Confira a conexão e tente de novo. Se uma delas foi descartada, escolha outra." onRetry={() => void query.refetch()} />
  }
  const { comparison, fromRevision, toRevision, toRevisionId } = query.data
  const sections = comparison.sections.filter((s) => s.changes.length > 0)
  return (
    <section aria-label={`Comparação da revisão ${fromRevision} com a revisão ${toRevision}`} className="space-y-3">
      <h3 className="text-base font-semibold">Revisão {fromRevision} → revisão {toRevision}<Dica nome="Comparar revisões" texto={CONFIGURATOR_DICAS.compararRevisoes} /></h3>
      <p className="text-sm text-muted-foreground" aria-live="polite">{countsText(comparison.added, comparison.removed, comparison.changed)}.</p>
      {sections.length === 0 ? <EmptyState title="Nada mudou entre as duas revisões." description="As regras, as perguntas e as tabelas são as mesmas." /> : sections.map((section) => (
        <div key={section.key} className="space-y-1">
          <h4 className="text-sm font-semibold">{section.title} <span className="font-normal text-muted-foreground tabular-nums">({section.changes.length})</span></h4>
          <ul className="space-y-1">
            {section.changes.map((change: ComparisonChange, index) => (
              <li key={`${change.elementId ?? 'x'}-${index}`} className="flex flex-wrap items-start justify-between gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
                <span className="min-w-0 flex-1"><StatusChip tone={KIND_TEXT[change.kind]?.tone ?? 'info'}>{KIND_TEXT[change.kind]?.label ?? change.kind}</StatusChip>{' '}{change.text}</span>
                {change.kind !== 'removed' && change.element !== 'more' && toRevisionId === draftId ? <button type="button" className={btn} onClick={() => onGo(change.element, change.elementId ?? null)}>Ir para</button> : null}
              </li>
            ))}
          </ul>
        </div>
      ))}
      {comparison.truncated ? <p role="note" className="text-xs text-muted-foreground">Algumas seções passaram do limite de frases e foram resumidas.</p> : null}
      {toRevisionId === draftId ? (
        <NextSteps title="Próximo passo" onDismiss={() => undefined} steps={[{ label: 'Simular', onSelect: onSimulate }, ...(onRelease ? [{ label: 'Liberar revisão', onSelect: onRelease }] : [])]} />
      ) : null}
    </section>
  )
}

/** Aba "Revisões": a lista das revisões, "Comparar com a anterior" em cada uma e a comparação de duas escolhidas (CFG-02d CA 10 e 15). */
export function RevisionsTab({ detail, draftId, request, onRequest, onGo, onSimulate, onRelease }: {
  detail: ConfiguratorDetail
  draftId: string | null
  request: CompareRequest | null
  onRequest: (request: CompareRequest | null) => void
  onGo: (element: string, id: string | null) => void
  onSimulate: () => void
  onRelease: (() => void) | null
}) {
  const sorted = [...detail.revisions].sort((a, b) => b.revision - a.revision)
  const [picked, setPicked] = useState<string[]>([])
  if (detail.revisions.length < 2) {
    return <EmptyState title="Só há uma revisão. A comparação aparece a partir da segunda." description="Depois de liberar a revisão, use “Revisar” para criar a próxima e ver o que mudou entre elas." />
  }
  const toggle = (id: string) => setPicked((p) => (p.includes(id) ? p.filter((x) => x !== id) : [...p.slice(-1), id]))
  const byNumber = (id: string) => detail.revisions.find((r) => r.id === id)!.revision
  const compareTwo = () => {
    const [a, b] = picked
    if (a && b) onRequest(byNumber(a) < byNumber(b) ? { from: a, to: b } : { from: b, to: a })
  }
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-semibold">Revisões<Dica nome="Comparar revisões" texto={CONFIGURATOR_DICAS.compararRevisoes} /></h2>
        <button type="button" className={btnPrimary} disabled={picked.length !== 2} onClick={compareTwo}>Comparar as duas escolhidas</button>
      </div>
      <ul aria-label="Revisões do configurador" className="space-y-1">
        {sorted.map((r) => {
          const previous = previousRevision(detail.revisions, r.id)
          return (
            <li key={r.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
              <label className="flex min-w-0 flex-1 items-center gap-2">
                <input type="checkbox" checked={picked.includes(r.id)} onChange={() => toggle(r.id)} aria-label={`Escolher a revisão ${r.revision} para comparar`} />
                <span className="font-semibold tabular-nums">Revisão {r.revision}</span>
                <StatusChip tone={r.status === 'Released' ? 'ok' : r.status === 'Draft' ? 'warn' : 'neutral'}>{STATUS_TEXT[r.status] ?? r.status}</StatusChip>
                <span className="text-muted-foreground">{r.releasedAt ? `liberada em ${formatDateTime(r.releasedAt)}${r.releasedByName ? ` por ${r.releasedByName}` : ''}` : `criada em ${formatDateTime(r.createdAt)}`}</span>
              </label>
              {previous ? <button type="button" className={btn} onClick={() => onRequest({ from: previous.id, to: r.id })}>Comparar com a anterior</button> : null}
            </li>
          )
        })}
      </ul>
      {request ? <CompareResult request={request} detail={detail} draftId={draftId} onGo={onGo} onSimulate={onSimulate} onRelease={onRelease} /> : <p className="text-sm text-muted-foreground">Escolha "Comparar com a anterior" numa revisão, ou marque duas para compará-las.</p>}
    </div>
  )
}
