import type { StandardBomDetail, StandardBomLineView, StandardBomSummary } from '@/api/generated/model'
import { formatBrDecimal } from '@/lib/decimal'
import type { StatusTone } from '@/components/ui/status-chip'
import type { BomLineDraft } from '../boms/boms'

/** Rótulos do editor da BOM na estrutura padrão (ENG-03): sem OS, a coluna é a quantidade por unidade na unidade de estoque. */
export const STANDARD_LABELS = { requirement: 'Por unidade, em estoque', submit: 'Salvar estrutura', noun: 'componente' }

/** Caminho da estrutura do produto. */
export const standardPath = (itemId: string) => `/app/engenharia/estruturas/${itemId}`

/** Linha da estrutura no editor da BOM (mesmo formato da linha da OS; sem saldo: a estrutura não reserva). */
export const standardDraft = (l: StandardBomLineView): BomLineDraft => ({
  id: l.id, itemId: l.itemId, itemCode: l.itemCode, itemName: l.itemName, itemActive: l.itemActive, stockUnitId: l.stockUnitId, stockUnitCode: l.stockUnitCode,
  units: l.units.length > 0 ? l.units : [{ unitId: l.stockUnitId, code: l.stockUnitCode, isStockUnit: true, toStock: 1 }],
  unitId: l.unitId, quantity: l.quantity.toFixed(4), scrapPct: l.scrapPct.toFixed(2), notes: l.notes ?? '', available: null, onHand: null, reserved: null,
})

export const standardDrafts = (bom: StandardBomDetail | null | undefined) => (bom?.lines ?? []).map(standardDraft)

/** Situação da estrutura na lista (CA 1): liberada (com ou sem rascunho da próxima revisão) ou só rascunho. */
export function standardSituation(r: Pick<StandardBomSummary, 'releasedRevision' | 'draftRevision'>): { label: string; tone: StatusTone } {
  const released = r.releasedRevision !== null && r.releasedRevision !== undefined
  const draft = r.draftRevision !== null && r.draftRevision !== undefined
  if (released && draft) return { label: `Liberada rev. ${r.releasedRevision} · rascunho da rev. ${r.draftRevision}`, tone: 'ok' }
  if (released) return { label: `Liberada rev. ${r.releasedRevision}`, tone: 'ok' }
  return { label: draft ? `Rascunho rev. ${r.draftRevision}` : 'Sem estrutura', tone: draft ? 'info' : 'warn' }
}

/** "Da estrutura padrão, rev. N" (ENG-03 CA 5 e 7). */
export const fromStandard = (revision: number) => `Da estrutura padrão, rev. ${revision}`

/** Quantidade por unidade na unidade de estoque, com até 6 casas (como a estrutura grava) e a unidade ("0,000025 KG"). */
export function perUnitQty(value: number | null | undefined, unit?: string): string {
  if (value === null || value === undefined) return '—'
  const text = formatBrDecimal(value.toFixed(6), 6).replace(/,?0+$/, '')
  return unit ? `${text} ${unit}` : text
}
