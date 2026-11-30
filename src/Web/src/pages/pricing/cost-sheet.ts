import type { CostSheetInput, CostSheetLineView, CostSheetView, CostSource, CostType } from '@/api/generated/model'
import type { ComboOption } from '@/components/form/combobox'
import { formatInstantDate } from '@/lib/format'

/** Linha no editor da ficha (PRC-02 CA 4 e 5): números como string normalizada ("1.5") ou null, como os inputs entregam. */
export interface SheetLineDraft {
  item: (ComboOption & { unit?: string }) | null
  party: ComboOption | null
  description: string
  workCenterId: string
  positionId: string
  quantity: string | null
  /** Material e mão de obra: vazio = custo vivo; preenchido = custo fixado. Demais: o valor. */
  unitCost: string | null
}

/** Exceções do item (CA 8): vazio herda da categoria ou da política. */
export interface SheetOverridesDraft {
  costBasis: CostSheetInput['costBasis'] | ''
  pct: string | null
  taxPct: string | null
  commissionPct: string | null
  expensesPct: string | null
  minMarginPct: string | null
  minPrice: string | null
  /** ENG-03: o material inclui a estrutura padrão liberada do produto acabado (lida, nunca copiada). */
  useStandardBom?: boolean
}

export const SHEET_SECTIONS: { type: CostType; label: string }[] = [
  { type: 'Material', label: 'Material' },
  { type: 'Labor', label: 'Mão de obra' },
  { type: 'Installation', label: 'Instalação' },
  { type: 'Freight', label: 'Frete' },
  { type: 'Tax', label: 'Impostos' },
  { type: 'Other', label: 'Outros' },
]

export const COST_BASIS_LABELS: Record<NonNullable<CostSheetInput['costBasis']>, string> = {
  AverageCost: 'Custo médio do estoque',
  LastPurchase: 'Última compra',
  Manual: 'Manual (custo fixado na linha)',
}

export const SHEET_DICAS = {
  referencia: 'Soma das linhas da ficha para uma unidade do item. É a base do preço sugerido e do mínimo. Se alguma linha estiver sem custo, ele fica em branco, para o sistema nunca sugerir um preço baixo demais.',
  fixado: 'Deixe em branco para o custo acompanhar a fonte (custo médio, última compra, custo-hora do cargo ou a ficha do componente). Ao digitar, o custo fica fixado e não muda mais sozinho.',
  base: 'De onde vem o custo do próprio item e dos componentes sem ficha. Em branco, segue a exceção da categoria ou a política de preço.',
  minimo: 'Menor preço aceito para este item. Um valor fixo aqui vence a margem mínima. Por enquanto é informativo; o bloqueio de venda abaixo dele chega depois.',
  herdado: 'Campo em branco usa o valor da exceção da categoria do item ou, sem exceção, o da política de preço.',
  estrutura: 'Os componentes e as quantidades vêm da estrutura padrão liberada na Engenharia, sem copiar: uma revisão nova liberada passa a valer aqui na hora. O custo de cada componente continua vivo.',
}

const text = (n: number | null | undefined) => (n === null || n === undefined ? null : String(n))
const num = (s: string | null) => (s === null || s.trim() === '' ? null : Number(s))

export const emptyLine = (): SheetLineDraft => ({ item: null, party: null, description: '', workCenterId: '', positionId: '', quantity: '1', unitCost: null })

export function lineDraftOf(l: CostSheetLineView, selfLabel = 'O próprio item'): SheetLineDraft {
  return {
    item: l.itemId ? { id: l.itemId, label: l.self ? selfLabel : `${l.itemCode ?? ''} ${l.itemName ?? ''}`.trim(), unit: l.unitCode ?? undefined } : null,
    party: l.partyId ? { id: l.partyId, label: l.partyName ?? 'Instalador' } : null,
    description: l.description ?? '',
    workCenterId: l.workCenterId ?? '',
    positionId: l.positionId ?? '',
    quantity: text(l.quantity),
    unitCost: l.costType === 'Material' || l.costType === 'Labor' ? text(l.fixedUnitCost) : text(l.unitCost),
  }
}

/** Linhas da ficha agrupadas por natureza, na ordem das seções; as da estrutura padrão (ENG-03) ficam de fora: são só leitura. */
export function rowsOf(view: CostSheetView): Record<CostType, SheetLineDraft[]> {
  const typed = view.lines.filter((l) => l.standardBomRevision == null && !l.fromKit)
  return Object.fromEntries(SHEET_SECTIONS.map((s) => [s.type, typed.filter((l) => l.costType === s.type).map((l) => lineDraftOf(l))])) as Record<CostType, SheetLineDraft[]>
}

export function overridesOf(view: CostSheetView): SheetOverridesDraft {
  return {
    costBasis: view.costBasis ?? '', pct: text(view.pct), taxPct: text(view.taxPct), commissionPct: text(view.commissionPct), expensesPct: text(view.expensesPct),
    minMarginPct: text(view.minMarginPct), minPrice: text(view.minPrice), useStandardBom: view.useStandardBom ?? false,
  }
}

/** Corpo do PUT/prévia: as linhas na ordem das seções (a resposta vem na mesma ordem), vazio herda. */
export function sheetInputOf(rows: Record<CostType, SheetLineDraft[]>, o: SheetOverridesDraft, version?: number | null): CostSheetInput {
  const lines = SHEET_SECTIONS.flatMap((s) => rows[s.type].map((r) => {
    const value = s.type !== 'Material' && s.type !== 'Labor'
    return {
      costType: s.type, description: r.description.trim() || null, itemId: s.type === 'Material' ? (r.item?.id ?? null) : null,
      workCenterId: s.type === 'Labor' ? r.workCenterId || null : null, positionId: s.type === 'Labor' ? r.positionId || null : null,
      partyId: s.type === 'Installation' ? (r.party?.id ?? null) : null, quantity: value ? 1 : (num(r.quantity) ?? 0), unitCost: num(r.unitCost),
    }
  }))
  return {
    lines, costBasis: o.costBasis === '' ? null : o.costBasis, pct: num(o.pct), taxPct: num(o.taxPct), commissionPct: num(o.commissionPct), expensesPct: num(o.expensesPct),
    minMarginPct: num(o.minMarginPct), minPrice: num(o.minPrice), version: version ?? null, useStandardBom: o.useStandardBom ?? false,
  }
}

/** Índice da 1ª linha de cada seção na lista plana (para achar a linha da prévia e o erro "lines[i]"). */
export function sectionOffsets(rows: Record<CostType, SheetLineDraft[]>): Record<CostType, number> {
  let n = 0
  return Object.fromEntries(SHEET_SECTIONS.map((s) => { const start = n; n += rows[s.type].length; return [s.type, start] })) as Record<CostType, number>
}

/** Origem do custo da linha (CA 5 e 6), em texto curto. */
export function sourceLabel(line: Pick<CostSheetLineView, 'source' | 'unitCost'> & Partial<Pick<CostSheetLineView, 'fixedAt' | 'sourceRevision'>>): string {
  const missing = line.unitCost === null || line.unitCost === undefined
  const labels: Record<CostSource, string> = {
    AverageCost: missing ? 'Sem custo médio' : 'Custo médio',
    LastPurchase: missing ? 'Sem compra' : 'Última compra',
    Manual: 'Sem custo: fixe o valor',
    Sheet: missing ? 'Ficha sem custo' : `Ficha do item${line.sourceRevision ? `, versão ${line.sourceRevision}` : ''}`,
    HourlyCost: missing ? 'Cargo sem custo-hora' : 'Custo-hora do cargo',
    Fixed: line.fixedAt ? `Fixado em ${formatInstantDate(line.fixedAt)}` : 'Custo fixado',
    Value: 'Valor digitado',
    None: 'Escolha para calcular',
  }
  return labels[line.source]
}

/** Linhas da estrutura padrão na ficha (ENG-03 CA 7): só leitura, depois das digitadas, com a revisão. */
export const standardLinesOf = (view: Pick<CostSheetView, 'lines'>) => view.lines.filter((l) => l.standardBomRevision != null)

/** Componentes do kit na ficha (CAT-09): só leitura, lidos do Catálogo, depois de tudo. */
export const kitLinesOf = (view: Pick<CostSheetView, 'lines'>) => view.lines.filter((l) => l.fromKit)
