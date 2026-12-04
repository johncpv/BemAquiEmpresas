import { useState } from 'react'
import { useGetConfiguration, useListConfigurations } from '@/api/generated/bemaqui'
import type { BomConfigurationOffer, SnapshotConfiguration } from '@/api/generated/model'
import { Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MEMORIAL_BOM_DICAS, specSideBySide } from './memorial-bom'

const warnNote = 'rounded-md border border-l-4 border-warn-soft border-l-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink'

/** Chip "Muda o que foi vendido" (CA 13), com a dica. */
export function CommercialChip() {
  return <span className="inline-flex items-center"><StatusChip tone="warn">Muda o que foi vendido</StatusChip><Dica nome="Muda o que foi vendido" texto={MEMORIAL_BOM_DICAS.vendido} /></span>
}

/**
 * Avisos do memorial na aba BOM (CA 12, 13, 15, 16, teto): diferente do vendido (com "Ver o que mudou"), muda o que foi vendido, produto diferente, acima do
 * teto e as linhas que ficam de fora com o motivo.
 */
export function MemorialNotices({ offer, sold, soldMessage }: { offer: BomConfigurationOffer; sold: SnapshotConfiguration | null; soldMessage: string | null }) {
  const [comparing, setComparing] = useState(false)
  return (
    <div className="space-y-2">
      {offer.commercialChanged ? <CommercialChip /> : null}
      {soldMessage ? (
        <div role="note" className={warnNote}>
          <p className="flex flex-wrap items-center justify-between gap-2">
            <span>{soldMessage}</span>
            <button type="button" className="text-sm font-semibold underline" aria-expanded={comparing} onClick={() => setComparing((c) => !c)}>{comparing ? 'Fechar comparação' : 'Ver o que mudou'}</button>
          </p>
          {comparing && sold ? <SoldComparison offer={offer} sold={sold} /> : null}
        </div>
      ) : null}
      {offer.productMismatch ? (
        <p role="note" className={warnNote}>
          O produto desta OS é diferente do recomendado no memorial{offer.productCode ? ` (${offer.productCode} · ${offer.productName ?? ''})` : ''}. Confira antes de criar a BOM.
        </p>
      ) : null}
      {offer.overLimit ? (
        <p role="note" className={warnNote}>O memorial tem mais itens do que a BOM aceita ({offer.maxLines} linhas). Divida o produto em conjuntos ou monte a BOM à mão.</p>
      ) : null}
      {offer.excluded.length > 0 ? (
        <details className="rounded-md border border-border bg-card px-3 py-2 text-sm">
          <summary className="cursor-pointer font-semibold">{offer.excluded.length} {offer.excluded.length === 1 ? 'item do memorial fica' : 'itens do memorial ficam'} de fora da BOM</summary>
          <ul className="mt-1 space-y-1">
            {offer.excluded.map((e) => <li key={e.itemId}><b className="font-semibold">{e.itemCode || '—'}</b> {e.itemName} · <span className="text-muted-foreground">{e.reason}</span></li>)}
          </ul>
        </details>
      ) : null}
    </div>
  )
}

/** "Ver o que mudou" (CA 12): respostas e especificação lado a lado, o vendido (contrato e memorial vendido) e o vigente. */
function SoldComparison({ offer, sold }: { offer: BomConfigurationOffer; sold: SnapshotConfiguration }) {
  const current = useGetConfiguration(offer.configurationId)
  const rows = useListConfigurations({ tab: 'all', q: sold.number, pageSize: 50 })
  const soldId = rows.data?.items.find((r) => r.rootId === sold.rootId && r.revision === sold.revision)?.id ?? ''
  const soldView = useGetConfiguration(soldId, { query: { enabled: !!soldId } })
  if (current.isPending || rows.isPending) return <Skeleton className="mt-2 h-24" />
  if (current.isError) return <p className="mt-2">Não foi possível carregar o memorial vigente. Feche e abra de novo.</p>
  const spec = specSideBySide(sold.specification, current.data.specification)
  const answers = soldView.data ? specSideBySide(soldView.data.answers, current.data.answers) : null
  return (
    <div className="mt-2 space-y-3 text-foreground">
      <SideBySide caption={`Especificação (vendido: rev. ${sold.revision}; vigente: rev. ${offer.revision})`} rows={spec} />
      {answers ? <SideBySide caption="Respostas" rows={answers} /> : <p className="text-sm text-muted-foreground">As respostas do memorial vendido não estão disponíveis para você; a especificação acima é a do contrato.</p>}
    </div>
  )
}

function SideBySide({ caption, rows }: { caption: string; rows: ReturnType<typeof specSideBySide> }) {
  return (
    <table className="w-full text-sm">
      <caption className="text-left font-semibold">{caption}</caption>
      <thead><tr className="text-left text-muted-foreground"><th scope="col">Campo</th><th scope="col">Vendido</th><th scope="col">Vigente</th></tr></thead>
      <tbody className="tabular-nums">
        {rows.map((r) => (
          <tr key={r.label} className={r.changed ? 'font-semibold' : undefined}>
            <th scope="row" className="pr-2 text-left font-normal">{r.label}</th><td className="pr-2">{r.before}</td><td>{r.after}{r.changed ? ' (mudou)' : ''}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
