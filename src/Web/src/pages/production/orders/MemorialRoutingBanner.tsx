import { applyFabricationMemorialRouting, useGetFabricationMemorialRouting } from '@/api/generated/bemaqui'
import type { FabricationMemorialRoutingView } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { MEMORIAL_ROUTING_DICA, changesText, hoursText } from './memorial-routing'

/**
 * Faixa das etapas da OS (CFG-06 CA 8 e 9): "Etapas ajustadas pelo memorial CFG-…, rev. N" com o que saiu, as horas que mudaram e os avisos; e, na OS
 * aberta e não iniciada cujo item tem memorial validado com regras de roteiro ainda não aplicado, "Aplicar o roteiro do memorial" com a prévia e a
 * confirmação. Só as etapas mudam: nada de estoque, financeiro ou fiscal.
 */
export function MemorialRoutingBanner({ orderId, version, onApplied }: { orderId: string; version: number; onApplied: () => Promise<void> }) {
  const canEdit = useCan('production.edit')
  const query = useGetFabricationMemorialRouting(orderId)
  const view: FabricationMemorialRoutingView | undefined = query.data
  if (!view || (!view.applied && !(view.canApply && canEdit))) return null
  const lines = view.applied ? changesText(view.removed, view.changed) : []
  const preview = view.preview
  return (
    <div role="note" className="space-y-1 rounded-md border border-border bg-muted px-3 py-2 text-sm">
      {view.applied ? (
        <>
          <p className="flex items-center font-semibold">Etapas ajustadas pelo memorial {view.label}<Dica nome="Etapas ajustadas pelo memorial" texto={MEMORIAL_ROUTING_DICA} /></p>
          {lines.length > 0 ? <ul className="list-disc pl-5">{lines.map((l) => <li key={l}>{l}</li>)}</ul> : <p className="text-muted-foreground">As regras mantiveram as etapas e as horas do roteiro.</p>}
          {view.warnings.length > 0 ? <ul className="list-disc pl-5 text-warn-ink">{view.warnings.map((w) => <li key={w}>{w}</li>)}</ul> : null}
        </>
      ) : null}
      {view.canApply && canEdit && preview ? (
        <div className="flex flex-wrap items-center gap-2">
          <span>{view.applied ? `Há um memorial mais novo (${preview.label}).` : `O item tem memorial validado com regras de roteiro (${preview.label}).`}</span>
          <ConfirmDialog verb="Aplicar o roteiro do memorial" done="Roteiro do memorial aplicado" title="Aplicar o roteiro do memorial?"
            description={`As etapas desta OS voltam ao roteiro e são ajustadas pelo memorial ${preview.label}. Ficam ${preview.stepCount} etapas, ${hoursText(preview.totalHours)} h no total. Só as etapas mudam.`}
            impact={(
              <ul className="list-disc pl-5 text-sm">
                {changesText(preview.removed, preview.changed).map((l) => <li key={l}>{l}</li>)}
                {preview.warnings.map((w) => <li key={w} className="text-warn-ink">{w}</li>)}
              </ul>
            )}
            trigger={<button type="button" className="rounded-md border border-border bg-card px-3 py-1.5 text-sm font-semibold">Aplicar o roteiro do memorial</button>}
            onReload={onApplied}
            onConfirm={async () => { await applyFabricationMemorialRouting(orderId, { version }); await query.refetch(); await onApplied() }} />
        </div>
      ) : null}
    </div>
  )
}
