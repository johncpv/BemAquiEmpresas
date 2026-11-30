import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { type ReactNode, useEffect, useState } from 'react'
import {
  getGetItemCostSheetQueryKey, listPricingInstallers, listPricingItems, previewItemCostSheet, saveItemCostSheet, useGetItemCostSheet, useListPricingPositions,
  useListPricingWorkCenters,
} from '@/api/generated/bemaqui'
import type { CostSheetLineView, CostSheetView, CostType, PricingPositionOption, PricingWorkCenterOption } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { type ComboOption, Combobox } from '@/components/form/combobox'
import { FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput, PercentInput, QuantityInput } from '@/components/form/inputs'
import { type RowsColumn, RowsEditor } from '@/components/form/rows-editor'
import { RecordHistory } from '@/components/history/RecordHistory'
import { notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { NextSteps } from '@/components/ui/next-steps'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import {
  COST_BASIS_LABELS, emptyLine, overridesOf, rowsOf, SHEET_DICAS, SHEET_SECTIONS, type SheetLineDraft, type SheetOverridesDraft, sectionOffsets, sheetInputOf,
  sourceLabel, standardLinesOf, kitLinesOf,
} from './cost-sheet'
import { qty } from '@/pages/engineering/boms/boms'
import { fromStandard } from '@/pages/engineering/standard/standard-boms'
import { formatPct, POLICY_PATH, usePricingState } from './pricing'

/**
 * Ficha de custo padrão do item (PRC-02): aba "Custo e preço" do item e seção do produto do Catálogo. Linhas por natureza com o editor do
 * orçamento, custos vivos das fontes (ou fixados), exceções do item e o resultado calculado pelo servidor (prévia enquanto edita).
 */
export function ItemCostSheet({ itemId }: { itemId: string }) {
  const query = useGetItemCostSheet(itemId)
  // Fica no pai: depois de salvar, o editor remonta com a versão nova e o próximo passo continua na tela.
  const [steps, setSteps] = useState(false)
  if (query.isPending) return <div className="space-y-3"><Skeleton className="h-24" /><Skeleton className="h-64" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="A ficha de custo não carregou." message="Verifique a conexão e tente de novo. Se continuar, confira se a política de preço está configurada." onRetry={() => void query.refetch()} />
  }

  return <SheetEditor key={`${String(query.data.version)}-${String(query.data.saved)}`} itemId={itemId} view={query.data} steps={steps} setSteps={setSteps} />
}

function SheetEditor({ itemId, view, steps, setSteps }: { itemId: string; view: CostSheetView; steps: boolean; setSteps: (v: boolean) => void }) {
  const { canEdit } = usePricingState()
  const client = useQueryClient()
  const navigate = useNavigate()
  const positions = useListPricingPositions()
  const centers = useListPricingWorkCenters()
  const [rows, setRows] = useState(() => rowsOf(view))
  const [overrides, setOverrides] = useState<SheetOverridesDraft>(() => overridesOf(view))
  const [preview, setPreview] = useState<CostSheetView>(view)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [formError, setFormError] = useState<string | undefined>()
  const [saving, setSaving] = useState(false)
  const [history, setHistory] = useState(false)
  const input = sheetInputOf(rows, overrides, view.version)
  const dirty = JSON.stringify(input) !== JSON.stringify(sheetInputOf(rowsOf(view), overridesOf(view), view.version))
  const offsets = sectionOffsets(rows)
  const shown = dirty ? preview : view

  // Prévia (CA 9): o mesmo cálculo do servidor, 400 ms depois da última mudança.
  const body = JSON.stringify(input)
  useEffect(() => {
    if (!dirty) return
    const timer = setTimeout(() => {
      previewItemCostSheet(itemId, JSON.parse(body)).then((p) => { setPreview(p); setErrors({}) }).catch((e: unknown) => {
        if (e instanceof ApiError) setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0]])))
      })
    }, 400)
    return () => clearTimeout(timer)
  }, [body, dirty, itemId])

  const lineOf = (type: CostType, i: number): CostSheetLineView | undefined => shown.lines[offsets[type] + i]
  const save = async () => {
    setSaving(true)
    setFormError(undefined)
    try {
      const saved = await saveItemCostSheet(itemId, input)
      client.setQueryData(getGetItemCostSheetQueryKey(itemId), saved)
      notifySuccess(`Ficha salva (versão ${saved.revision ?? 1})`)
      setErrors({})
      setSteps(true)
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fields).length > 0) setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0]])))
      setFormError(e instanceof ApiError ? e.message : 'Não foi possível salvar a ficha.')
    } finally {
      setSaving(false)
    }
  }

  const result = shown.result
  const inherited = shown.inherited
  const from = inherited.categoryRuleName ? `categoria ${inherited.categoryRuleName}` : 'política'
  const missing = shown.missingCostLines

  return (
    <div className="space-y-4">
      {!view.saved ? (
        <p role="status" className="rounded-md border border-info-soft bg-card px-3 py-2 text-sm">
          Ficha sugerida pelo tipo do item. Revise as linhas e clique em <strong>Salvar ficha</strong>; nada foi gravado ainda.
        </p>
      ) : null}
      {steps ? (
        <NextSteps onDismiss={() => setSteps(false)} steps={[
          ...(view.missingCostLines > 0 ? [{ label: 'Fixar o custo das linhas sem custo', onSelect: () => document.querySelector<HTMLElement>('[data-missing="true"] input')?.focus() }] : []),
          { label: 'Ajustar a política de preço', onSelect: () => void navigate({ to: POLICY_PATH as never }) },
          { label: 'Ver histórico da ficha', onSelect: () => setHistory(true) },
        ]} />
      ) : null}

      <section aria-label="Resultado da ficha" aria-live="polite" className="grid gap-3 rounded-md border border-border bg-card p-3 sm:grid-cols-2 lg:grid-cols-4">
        <Figure label={<>Custo de referência<Dica nome="Custo de referência" texto={SHEET_DICAS.referencia} /></>} value={result.referenceCost}
          empty={missing > 0 ? `Sem custo: ${missing === 1 ? '1 linha' : `${missing} linhas`} sem custo` : 'Sem custo de referência'} />
        <Figure label="Preço sugerido" value={result.suggestedPrice} empty={inherited.pct == null && overrides.pct == null ? 'Sem % de margem ou markup' : '—'} />
        <Figure label={<>Preço mínimo<Dica nome="Preço mínimo" texto={SHEET_DICAS.minimo} /></>} value={result.minimumPrice} empty="Sem mínimo" />
        <div className="space-y-0.5">
          <p className="text-xs font-medium text-muted-foreground">Margem de contribuição</p>
          <p className="text-lg font-semibold tabular-nums">{result.marginPct == null ? '—' : formatPct(result.marginPct)}</p>
          <p className="text-xs text-muted-foreground">Despesas por dentro: {formatPct(result.variablePct)}</p>
        </div>
      </section>
      {view.saved && view.revision ? (
        <p className="text-xs text-muted-foreground">Versão {view.revision}{view.updatedAt ? `, salva em ${formatInstantDate(view.updatedAt)}` : ''}.{dirty ? ' Há mudanças não salvas.' : ''}</p>
      ) : null}

      <fieldset disabled={!canEdit} className="space-y-4">
        <FormError message={formError ?? errors.lines} />
        {SHEET_SECTIONS.map((s) => (
          <section key={s.type} aria-label={s.label} className="space-y-2">
            <h3 className="flex items-center justify-between text-sm font-semibold">
              <span>{s.label}</span>
              <span className="text-xs font-normal">Subtotal <Money value={shown.lines.slice(offsets[s.type], offsets[s.type] + rows[s.type].length).concat(s.type === 'Material' && overrides.useStandardBom ? standardLinesOf(shown) : []).concat(s.type === 'Material' ? kitLinesOf(shown) : []).reduce((n, l) => n + (l.total ?? 0), 0)} /></span>
            </h3>
            {s.type === 'Material' && kitLinesOf(shown).length > 0 ? <KitMaterial view={shown} /> : null}
            {s.type === 'Material' && view.standardBom ? (
              <StandardMaterial view={shown} revision={view.standardBom.revision} checked={overrides.useStandardBom ?? false} error={errors.useStandardBom}
                onChange={(v) => setOverrides((o) => ({ ...o, useStandardBom: v }))} />
            ) : null}
            {s.type === 'Material' && !view.standardBom && overrides.useStandardBom ? (
              <p role="alert" className="text-xs text-crit-ink">
                A estrutura padrão deste item não está mais liberada.{' '}
                <button type="button" className="font-semibold underline" onClick={() => setOverrides((o) => ({ ...o, useStandardBom: false }))}>Deixar de usar a estrutura</button>
              </p>
            ) : null}
            <RowsEditor noun={`linha de ${s.label.toLowerCase()}`} rows={rows[s.type]} onChange={(next) => setRows((r) => ({ ...r, [s.type]: next }))}
              newRow={emptyLine} max={100} duplicate disabled={!canEdit} rowError={(i) => rowError(errors, offsets[s.type] + i)}
              columns={sheetColumns(s.type, view, positions.data ?? [], centers.data ?? [], (i) => lineOf(s.type, i))} />
          </section>
        ))}

        <section aria-label="Despesas e margem do item" className="space-y-3 border-t border-border pt-3">
          <h3 className="inline-flex items-center text-sm font-semibold">Despesas e margem do item<Dica nome="Herança" texto={SHEET_DICAS.herdado} /></h3>
          <p className="text-xs text-muted-foreground">Em branco, herda da {from}.</p>
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <label className="space-y-1 text-sm font-medium">
              <span className="inline-flex items-center">Base de custo<Dica nome="Base de custo" texto={SHEET_DICAS.base} /></span>
              <select value={overrides.costBasis ?? ''} onChange={(e) => setOverrides((o) => ({ ...o, costBasis: e.target.value as SheetOverridesDraft['costBasis'] }))} className={inputClass}>
                <option value="">Herdar ({COST_BASIS_LABELS[inherited.costBasis]})</option>
                {Object.entries(COST_BASIS_LABELS).map(([v, l]) => <option key={v} value={v}>{l}</option>)}
              </select>
            </label>
            <Pct label={shown.effective.mode === 'Margin' ? 'Margem %' : 'Markup %'} field="pct" inherited={inherited.pct} value={overrides.pct} error={errors.pct} onChange={(v) => setOverrides((o) => ({ ...o, pct: v }))} />
            <Pct label="Impostos %" field="taxPct" inherited={inherited.taxPct} value={overrides.taxPct} error={errors.taxPct} onChange={(v) => setOverrides((o) => ({ ...o, taxPct: v }))} />
            <Pct label="Comissão %" field="commissionPct" inherited={inherited.commissionPct} value={overrides.commissionPct} error={errors.commissionPct} onChange={(v) => setOverrides((o) => ({ ...o, commissionPct: v }))} />
            <Pct label="Despesas variáveis %" field="expensesPct" inherited={inherited.expensesPct} value={overrides.expensesPct} error={errors.expensesPct} onChange={(v) => setOverrides((o) => ({ ...o, expensesPct: v }))} />
            <Pct label="Margem mínima %" field="minMarginPct" inherited={inherited.minMarginPct} value={overrides.minMarginPct} error={errors.minMarginPct} onChange={(v) => setOverrides((o) => ({ ...o, minMarginPct: v }))} />
            <label className="space-y-1 text-sm font-medium">
              <span>Mínimo fixo</span>
              <MoneyInput aria-label="Mínimo fixo" placeholder="Sem valor fixo" value={overrides.minPrice} aria-invalid={errors.minPrice ? true : undefined} onChange={(v) => setOverrides((o) => ({ ...o, minPrice: v }))} />
              {errors.minPrice ? <span className="block text-xs text-crit-ink">{errors.minPrice}</span> : null}
            </label>
          </div>
        </section>

        {canEdit ? (
          <div className="flex justify-end">
            <button type="button" disabled={saving || (view.saved && !dirty)} onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50">
              {saving ? 'Salvando…' : 'Salvar ficha'}
            </button>
          </div>
        ) : <p className="text-xs text-muted-foreground">Só leitura: para mudar a ficha, peça a permissão de editar a Precificação.</p>}
      </fieldset>

      {view.id ? (
        <details open={history} onToggle={(e) => setHistory((e.target as HTMLDetailsElement).open)} className="rounded-md border border-border p-3">
          <summary className="cursor-pointer text-sm font-semibold">Histórico da ficha</summary>
          <div className="mt-3"><RecordHistory entity="CostSheet" id={view.id} /></div>
        </details>
      ) : null}
    </div>
  )
}

function Figure({ label, value, empty }: { label: ReactNode; value?: number | null; empty: string }) {
  return (
    <div className="space-y-0.5">
      <p className="inline-flex items-center text-xs font-medium text-muted-foreground">{label}</p>
      {value == null ? <p className="text-sm text-muted-foreground">{empty}</p> : <p className="text-lg font-semibold"><Money value={value} /></p>}
    </div>
  )
}

function Pct({ label, field, inherited, value, error, onChange }: { label: string; field: string; inherited?: number | null; value: string | null; error?: string; onChange: (v: string | null) => void }) {
  return (
    <label className="space-y-1 text-sm font-medium">
      <span>{label}</span>
      <PercentInput aria-label={label} name={field} scale={4} value={value} placeholder={inherited == null ? 'Sem valor herdado' : `Herda ${formatPct(inherited)}`} aria-invalid={error ? true : undefined} onChange={onChange} />
      {error ? <span className="block text-xs text-crit-ink">{error}</span> : null}
    </label>
  )
}

function rowError(errors: Record<string, string>, index: number) {
  const prefix = `lines[${index}]`
  return Object.entries(errors).find(([k]) => k === prefix || k.startsWith(prefix + '.'))?.[1]
}

const searchItems = async (term: string) => (await listPricingItems({ q: term })).map((i) => ({ id: i.id, label: `${i.code} ${i.name}`, unit: i.unitCode }))
const searchInstallers = async (term: string) => (await listPricingInstallers({ q: term })).map((p) => ({ id: p.id, label: p.name, hint: p.document ?? undefined }))

/** Custo e origem da linha, como a prévia do servidor calculou (CA 5 e 6). */
function LiveCost({ line }: { line?: CostSheetLineView }) {
  if (!line) return <span className="text-xs text-muted-foreground">—</span>
  const missing = line.unitCost == null
  return (
    <span className="flex flex-col items-start gap-0.5" data-missing={missing ? 'true' : undefined}>
      {missing ? <StatusChip tone="warn">Sem custo</StatusChip> : <Money value={line.unitCost ?? 0} className="text-sm" />}
      <span className="text-xs text-muted-foreground">{sourceLabel(line)}</span>
    </span>
  )
}

/** Colunas por natureza (CA 4): material com item, quantidade e custo; mão de obra com centro, cargo e horas; demais pelo valor. */
function sheetColumns(type: CostType, view: CostSheetView, positions: PricingPositionOption[], centers: PricingWorkCenterOption[], line: (i: number) => CostSheetLineView | undefined): RowsColumn<SheetLineDraft>[] {
  const total = (_: SheetLineDraft, i: number) => {
    const l = line(i)
    return l?.total == null ? <span className="text-xs text-muted-foreground">—</span> : <Money value={l.total} />
  }
  const fixed = (label: string) => ({
    label, width: '9rem', render: (r: SheetLineDraft, i: number, set: (p: Partial<SheetLineDraft>) => void) => (
      <span className="space-y-1" data-missing={line(i)?.unitCost == null ? 'true' : undefined}>
        <MoneyInput aria-label={`${label} da linha ${i + 1}`} value={r.unitCost} placeholder="Vivo" onChange={(v) => set({ unitCost: v })} />
      </span>
    ),
  })
  const self: ComboOption & { unit?: string } = { id: view.itemId, label: 'O próprio item', unit: view.unitCode }
  if (type === 'Material') return [
    { label: 'Item', width: 'minmax(10rem, 2fr)', render: (r, i, set) => (
      <span className="flex flex-col gap-1">
        <Combobox aria-label={`Item da linha ${i + 1}`} queryKey={['pricing-items']} search={async (t) => [...(t ? [] : [self]), ...(await searchItems(t)).filter((o) => o.id !== view.itemId)]}
          value={r.item?.id ?? null} selected={r.item} placeholder="Busque o item" onChange={(o) => set({ item: o as SheetLineDraft['item'] })} />
        {r.item?.id !== view.itemId ? <button type="button" onClick={() => set({ item: self })} className="self-start text-xs font-semibold text-primary">Usar o próprio item</button> : null}
      </span>
    ) },
    { label: 'Quantidade', width: '7rem', render: (r, i, set) => <span className="flex items-center gap-1"><QuantityInput aria-label={`Quantidade da linha ${i + 1}`} value={r.quantity} onChange={(v) => set({ quantity: v })} /><span className="text-xs text-muted-foreground">{r.item?.unit}</span></span> },
    { label: 'Custo atual', width: '9rem', render: (_, i) => <LiveCost line={line(i)} /> },
    fixed('Custo fixado'),
    { label: 'Total', width: '7rem', render: total },
  ]
  if (type === 'Labor') return [
    { label: 'Centro de trabalho', width: 'minmax(8rem, 1fr)', render: (r, i, set) => (
      <select aria-label={`Centro da linha ${i + 1}`} value={r.workCenterId} onChange={(e) => { const only = positions.filter((p) => p.defaultWorkCenterId === e.target.value); set({ workCenterId: e.target.value, positionId: only.length === 1 ? only[0].id : r.positionId }) }} className={inputClass}>
        <option value="">Sem centro</option>{centers.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
      </select>
    ) },
    { label: 'Cargo', width: 'minmax(8rem, 1fr)', render: (r, i, set) => <select aria-label={`Cargo da linha ${i + 1}`} value={r.positionId} onChange={(e) => set({ positionId: e.target.value })} className={inputClass}><option value="">Escolha</option>{positions.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select> },
    { label: 'Horas', width: '6rem', render: (r, i, set) => <QuantityInput aria-label={`Horas da linha ${i + 1}`} value={r.quantity} onChange={(v) => set({ quantity: v })} /> },
    { label: 'Custo-hora', width: '9rem', render: (_, i) => <LiveCost line={line(i)} /> },
    fixed('Custo-hora fixado'),
    { label: 'Total', width: '7rem', render: total },
  ]
  return [
    ...(type === 'Installation' ? [{ label: 'Instalador (opcional)', width: 'minmax(8rem, 1fr)', render: (r: SheetLineDraft, i: number, set: (p: Partial<SheetLineDraft>) => void) => <Combobox aria-label={`Instalador da linha ${i + 1}`} queryKey={['pricing-installers']} search={searchInstallers} value={r.party?.id ?? null} selected={r.party} placeholder="Busque" onChange={(o) => set({ party: o })} /> }] : []),
    { label: type === 'Other' ? 'Descrição (obrigatória)' : 'Descrição', width: 'minmax(8rem, 2fr)', render: (r, i, set) => <input aria-label={`Descrição da linha ${i + 1}`} value={r.description} maxLength={200} onChange={(e) => set({ description: e.target.value })} className={inputClass} /> },
    { label: 'Valor', width: '9rem', render: (r, i, set) => <MoneyInput aria-label={`Valor da linha ${i + 1}`} value={r.unitCost} onChange={(v) => set({ unitCost: v })} /> },
  ]
}

/**
 * "Usar a estrutura padrão (rev. N)" (ENG-03 CA 7): o material do produto acabado lido da estrutura liberada da Engenharia, sem copiar; cada linha
 * só leitura, com o custo vivo e a origem. As linhas digitadas continuam embaixo ("Manual").
 */
/** CAT-09: o material do kit vem dos componentes cadastrados no produto (só leitura); a ficha soma o custo de referência de cada um. */
function KitMaterial({ view }: { view: CostSheetView }) {
  return (
    <div className="space-y-2 rounded-md border border-border bg-muted p-3">
      <p className="text-sm font-medium">Componentes do kit (do Catálogo)</p>
      <ul aria-label="Componentes do kit" className="space-y-1">
        {kitLinesOf(view).map((l) => (
          <li key={l.itemId ?? ''} className="flex flex-wrap items-start justify-between gap-2 rounded-md border border-border bg-card px-2 py-1.5 text-sm">
            <span>
              <b className="font-semibold">{l.itemCode}</b> {l.itemName}
              <span className="block text-xs text-muted-foreground tabular-nums">{qty(l.quantity, l.unitCode ?? undefined)} · Do kit</span>
            </span>
            <LiveCost line={l} />
          </li>
        ))}
      </ul>
      <p className="text-xs text-muted-foreground">Para mudar os componentes, edite o kit no produto. As linhas digitadas abaixo (embalagem, mão de obra) somam ao custo.</p>
    </div>
  )
}

function StandardMaterial({ view, revision, checked, error, onChange }: { view: CostSheetView; revision: number; checked: boolean; error?: string; onChange: (v: boolean) => void }) {
  const lines = standardLinesOf(view)
  return (
    <div className="space-y-2 rounded-md border border-border bg-muted p-3">
      <label className="flex items-center gap-2 text-sm font-medium">
        <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} aria-invalid={error ? true : undefined} />
        <span className="inline-flex items-center">Usar a estrutura padrão (rev. {revision})<Dica nome="Estrutura padrão" texto={SHEET_DICAS.estrutura} /></span>
      </label>
      {error ? <span className="block text-xs text-crit-ink">{error}</span> : null}
      {checked ? (
        lines.length === 0 ? <Skeleton className="h-10" /> : (
          <ul aria-label="Material da estrutura padrão" className="space-y-1">
            {lines.map((l) => (
              <li key={l.itemId ?? ''} className="flex flex-wrap items-start justify-between gap-2 rounded-md border border-border bg-card px-2 py-1.5 text-sm">
                <span>
                  <b className="font-semibold">{l.itemCode}</b> {l.itemName}
                  <span className="block text-xs text-muted-foreground tabular-nums">{qty(l.quantity, l.unitCode ?? undefined)} · {fromStandard(l.standardBomRevision ?? revision)}</span>
                </span>
                <LiveCost line={l} />
              </li>
            ))}
          </ul>
        )
      ) : null}
      {checked ? <p className="text-xs text-muted-foreground">As linhas de material digitadas abaixo continuam na ficha. Remova as que a estrutura já cobre.</p> : null}
    </div>
  )
}
