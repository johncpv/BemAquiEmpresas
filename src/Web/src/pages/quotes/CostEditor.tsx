import { useState } from 'react'
import { getLastMaterialCost, setQuoteItemCosts, useListQuotePositions, useListQuoteWorkCenters } from '@/api/generated/bemaqui'
import type { CostType, QuoteCostDetail, QuoteCostLineInput, QuoteCostLineView, QuoteItemCostView, QuotePricingMode } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { FormError } from '@/components/form/form'
import { PercentInput } from '@/components/form/inputs'
import { RowsEditor } from '@/components/form/rows-editor'
import { notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { Dica } from '@/help/Dica'
import { type CostDraft, costColumns, emptyCost } from './cost-columns'
import { COST_SECTIONS, costOriginLabel, costSourceLabel, lineTotal, pctLabel, QUOTE_DICAS, suggested } from './quotes'

const toDraft = (l: QuoteCostLineView): CostDraft => ({
  item: l.itemId ? { id: l.itemId, label: l.itemName ?? '', unit: l.unitCode ?? undefined } : null, party: l.partyId ? { id: l.partyId, label: 'Instalador' } : null,
  description: l.description ?? '', workCenterId: l.workCenterId ?? '', positionId: l.positionId ?? '', quantity: String(l.quantity), unitCost: String(l.unitCost),
})
const num = (v: string | null) => (v ? Number(v) : 0)
const MEMORIAL_ORIGIN = 'Configuration'
const pctText = (v: number | null | undefined) => (v === null || v === undefined ? null : String(v))

interface Props { quoteId: string; itemId: string; cost: QuoteItemCostView; mode: QuotePricingMode; defaultPct: number | null; version: number; editable: boolean; onSaved: (d: QuoteCostDetail) => Promise<void> }

/**
 * Composição de custo do item (CA 8 a 12): uma seção por natureza, subtotal, custo unitário e preço sugerido ao vivo. PRC-03: origem da cópia (ficha
 * ou próprio item) e de cada custo, e as despesas % "por dentro" (só nas linhas com Precificação ou com despesas).
 */
export function CostEditor({ quoteId, itemId, cost, mode, defaultPct, version, editable, onSaved }: Props) {
  const positions = useListQuotePositions()
  const centers = useListQuoteWorkCenters()
  // CFG-03b I-3: as linhas que vieram do memorial não são editadas aqui; voltam iguais ao salvar e só mudam por Reconfigurar ou Atualizar o item.
  const memorial = cost.lines.filter((l) => l.origin === MEMORIAL_ORIGIN)
  const memorialTotal = memorial.reduce((n, l) => n + l.total, 0)
  const [rows, setRows] = useState<Record<CostType, CostDraft[]>>(() => Object.fromEntries(COST_SECTIONS.map((s) => [s.type, cost.lines.filter((l) => l.costType === s.type && l.origin !== MEMORIAL_ORIGIN).map(toDraft)])) as Record<CostType, CostDraft[]>)
  const [pct, setPct] = useState<string | null>(cost.pct === null || cost.pct === undefined ? null : String(cost.pct))
  const showExpenses = cost.priceSource != null || cost.taxPct != null || cost.commissionPct != null || cost.expensesPct != null
  const [tax, setTax] = useState<string | null>(pctText(cost.taxPct))
  const [commission, setCommission] = useState<string | null>(pctText(cost.commissionPct))
  const [expenses, setExpenses] = useState<string | null>(pctText(cost.expensesPct))
  const variable = num(tax) + num(commission) + num(expenses)
  const origin = costOriginLabel(cost.costOrigin, cost.costSheetRevision)
  const sources = (type: CostType) => [...new Set(cost.lines.filter((l) => l.costType === type).map((l) => costSourceLabel(l.costSource)).filter((s): s is string => s !== null))]
  const [error, setError] = useState<string | undefined>()
  const [saving, setSaving] = useState(false)
  const hourly = (id: string) => positions.data?.find((p) => p.id === id)?.hourlyCost ?? 0
  const lineCost = (type: CostType, r: CostDraft) => (type === 'Labor' ? lineTotal(num(r.quantity), hourly(r.positionId)) : type === 'Material' ? lineTotal(num(r.quantity), num(r.unitCost)) : num(r.unitCost))
  const subtotal = (type: CostType) => rows[type].reduce((n, r) => n + lineCost(type, r), type === 'Material' ? memorialTotal : 0)
  const unitCost = COST_SECTIONS.reduce((n, s) => n + subtotal(s.type), 0)
  const effective = pct === null || pct === '' ? defaultPct : Number(pct)
  const price = effective === null ? null : suggested(unitCost, mode, effective, variable, cost.rounding ?? undefined)
  const material = (row: number, id: string) => {
    void getLastMaterialCost(id).then((r) => {
      if (r.unitCost !== null && r.unitCost !== undefined) setRows((s) => ({ ...s, Material: s.Material.map((x, k) => (k === row && !x.unitCost ? { ...x, unitCost: String(r.unitCost) } : x)) }))
    })
  }

  const save = async () => {
    setSaving(true)
    setError(undefined)
    try {
      const kept: QuoteCostLineInput[] = memorial.map((l) => ({ costType: l.costType, description: l.description ?? null, itemId: l.itemId ?? null, workCenterId: null, positionId: null, partyId: null, quantity: l.quantity, unitCost: l.unitCost }))
      const lines = kept.concat(COST_SECTIONS.flatMap((s) => rows[s.type].map((r) => ({
        costType: s.type, description: r.description.trim() || null, itemId: r.item?.id ?? null, workCenterId: r.workCenterId || null, positionId: r.positionId || null, partyId: r.party?.id ?? null,
        quantity: s.type === 'Material' || s.type === 'Labor' ? num(r.quantity) : 1, unitCost: s.type === 'Labor' ? null : num(r.unitCost),
      }))))
      const saved = await setQuoteItemCosts(quoteId, itemId, {
        lines, pct: pct === null || pct === '' ? null : Number(pct), version,
        ...(showExpenses ? { taxPct: num(tax), commissionPct: num(commission), expensesPct: num(expenses) } : {}),
      })
      notifySuccess('Composição salva')
      await onSaved(saved)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar a composição.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <fieldset disabled={!editable} className="space-y-4 rounded-md border border-border bg-background p-3">
      <legend className="px-1 text-sm font-semibold">Composição de custo</legend>
      {origin ? <p className="inline-flex items-center text-xs text-muted-foreground">Origem: {origin}<Dica nome="Origem da composição" texto={QUOTE_DICAS.origemFicha} /></p> : null}
      <FormError message={error} />
      {COST_SECTIONS.map((s) => (
        <section key={s.type} aria-label={s.label} className="space-y-2">
          <h3 className="flex items-center justify-between text-sm font-semibold">
            <span className="inline-flex items-center">{s.label}{s.type === 'Tax' ? <Dica nome="Impostos estimados" texto={QUOTE_DICAS.impostos} /> : s.type === 'Labor' ? <Dica nome="Custo-hora do cargo" texto={QUOTE_DICAS.custoHora} /> : null}</span>
            <span className="text-xs font-normal">Subtotal <Money value={subtotal(s.type)} /></span>
          </h3>
          {s.type === 'Material' && memorial.length > 0 ? (
            <div className="space-y-1 rounded border border-border bg-muted/40 p-2 text-xs" aria-label="Linhas do memorial">
              <p className="font-medium">Do memorial: mudam só por Reconfigurar ou Atualizar o item</p>
              <ul className="space-y-0.5">
                {memorial.map((l) => <li key={l.id} className="flex justify-between gap-2"><span>{l.itemName ?? l.description}</span><span className="tabular-nums">{l.quantity} {l.unitCode ?? ''} · <Money value={l.total} /></span></li>)}
              </ul>
            </div>
          ) : null}
          {sources(s.type).length > 0 ? <p className="text-xs text-muted-foreground">Custo copiado: {sources(s.type).join(', ')}</p> : null}
          <RowsEditor noun={`linha de ${s.label.toLowerCase()}`} rows={rows[s.type]} onChange={(next) => setRows((r) => ({ ...r, [s.type]: next }))} newRow={emptyCost}
            columns={costColumns(s.type, positions.data ?? [], centers.data ?? [], material)} duplicate disabled={!editable} />
        </section>
      ))}
      {showExpenses ? (
        <div className="grid gap-3 border-t border-border pt-3 text-sm sm:grid-cols-3">
          <p className="inline-flex items-center font-medium sm:col-span-3">Despesas por dentro do preço<Dica nome="Despesas por dentro" texto={QUOTE_DICAS.despesas} /></p>
          <label className="space-y-1 font-medium">Impostos %<PercentInput scale={4} value={tax} onChange={setTax} /></label>
          <label className="space-y-1 font-medium">Comissão %<PercentInput scale={4} value={commission} onChange={setCommission} /></label>
          <label className="space-y-1 font-medium">Despesas variáveis %<PercentInput scale={4} value={expenses} onChange={setExpenses} /></label>
        </div>
      ) : null}
      <div className="flex flex-wrap items-end justify-between gap-3 border-t border-border pt-3 text-sm">
        <label className="space-y-1 font-medium">
          <span className="inline-flex items-center">{mode === 'Markup' ? 'Markup do item' : 'Margem do item'}<Dica nome={mode === 'Markup' ? 'Markup' : 'Margem'} texto={mode === 'Markup' ? QUOTE_DICAS.markup : QUOTE_DICAS.margem} /></span>
          <PercentInput scale={4} value={pct} placeholder={defaultPct === null ? 'Sem padrão' : `Padrão ${defaultPct}`} onChange={setPct} />
        </label>
        <p aria-live="polite" className="space-y-0.5 text-right">
          <span className="block">Custo unitário<Dica nome="Custo unitário do item" texto={QUOTE_DICAS.custoUnitario} />: <Money value={unitCost} className="font-semibold" /></span>
          <span className="block">Preço sugerido: {price === null ? <span className="text-muted-foreground">{effective === null ? 'defina o %' : '—'}</span> : <Money value={price} className="font-semibold" />}</span>
          {effective !== null ? <span className="block text-xs text-muted-foreground">{pctLabel(mode, effective)}</span> : <span className="block text-xs text-muted-foreground">{QUOTE_DICAS.padrao}</span>}
        </p>
      </div>
      {editable ? <div className="flex justify-end"><button type="button" disabled={saving} onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">Salvar composição</button></div> : null}
    </fieldset>
  )
}
