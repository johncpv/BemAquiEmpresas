import { useState } from 'react'
import { createBrand, useListBrands } from '@/api/generated/bemaqui'
import type { ProductSaleDataInput, ProductSaleDataView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormGrid } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import {
  BRAND_NONE, brandError, brandKey, cleanBrand, cleanDescription, contactWarnings, conversionHint, DESCRIPTION_MAX, emptyPackage, isUnrealistic, NO_BRANDS,
  packageSummary, readDays, readPackage, SALE_DICAS, UNREALISTIC, type PackageDraft, type WeightUnit,
} from './sale-data'

/** Rascunho dos dados de venda na tela (CAT-10a): texto como digitado; a conversão para a API é em {@link saleInput}. */
export type SaleDraft = {
  brandId: string | null
  brandName: string | null
  brandNone: boolean
  pkg: PackageDraft
  days: string
  description: string
}

const num = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n).replace('.', ','))

/** O rascunho a partir da ficha: a embalagem e o prazo próprios (na variação, vazio = igual ao principal). */
export function saleDraft(sale: ProductSaleDataView | null | undefined): SaleDraft {
  const p = sale?.package
  return {
    brandId: sale?.brandId ?? null,
    brandName: sale?.brandName ?? null,
    brandNone: sale?.brandNone ?? false,
    pkg: p ? { weight: String(p.weightG), unit: 'g', height: num(p.heightCm), width: num(p.widthCm), length: num(p.lengthCm) } : emptyPackage,
    days: sale?.manufacturingDays == null ? '' : String(sale.manufacturingDays),
    description: sale?.saleDescription ?? '',
  }
}

/** A gravação: erro do primeiro campo que não vale, ou a entrada da API. */
export function saleInput(draft: SaleDraft): { input?: ProductSaleDataInput; error?: string } {
  const pkg = readPackage(draft.pkg)
  if (pkg.error) return { error: pkg.error.message }
  const days = readDays(draft.days)
  if (days.error) return { error: days.error }
  const description = cleanDescription(draft.description)
  if (description && description.length > DESCRIPTION_MAX) return { error: 'A descrição de venda tem até 5.000 caracteres.' }
  return {
    input: {
      brandId: draft.brandNone ? null : draft.brandId, brandNone: draft.brandNone,
      packageWeightG: pkg.values?.weightG ?? null, packageHeightCm: pkg.values?.heightCm ?? null, packageWidthCm: pkg.values?.widthCm ?? null,
      packageLengthCm: pkg.values?.lengthCm ?? null, manufacturingDays: days.value, saleDescription: description,
    },
  }
}

/**
 * Campo "Marca" (CA 2, P6-09): busca por trecho sem acento nas marcas ativas, "Sem marca" explícito e "Criar a marca 'X'" no próprio campo. Marca
 * repetida (409 brand_exists) mostra a existente e oferece "Usar esta".
 */
export function BrandField({ draft, onChange, disabled }: { draft: SaleDraft; onChange: (d: Pick<SaleDraft, 'brandId' | 'brandName' | 'brandNone'>) => void; disabled?: boolean }) {
  const [q, setQ] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [existing, setExisting] = useState<{ id: string; name: string } | null>(null)
  const canEdit = useCan('catalog.edit')
  const typing = q !== null
  const brands = useListBrands({ q: q ?? undefined }, { query: { enabled: typing } })
  const shown = draft.brandNone ? BRAND_NONE : (draft.brandName ?? '')
  const list = brands.data ?? []
  const exact = !!q && list.some((b) => brandKey(b.name) === brandKey(q))
  const choose = (d: Pick<SaleDraft, 'brandId' | 'brandName' | 'brandNone'>) => { onChange(d); setQ(null); setError(null); setExisting(null) }

  const create = async () => {
    const name = cleanBrand(q ?? '')
    const invalid = brandError(name)
    if (invalid) { setError(invalid); return }
    try {
      const saved = await createBrand({ name })
      choose({ brandId: saved.id, brandName: saved.name, brandNone: false })
    } catch (e) {
      if (e instanceof ApiError && e.code === 'brand_exists' && e.data.brandActive === true) {
        setExisting({ id: String(e.data.brandId), name: String(e.data.brandName) })
      }
      setError(e instanceof ApiError ? e.message : 'Não foi possível criar a marca.')
    }
  }

  return (
    <Field label="Marca" size="md" dica={SALE_DICAS.marca} error={error ?? undefined}
      hint={!typing && !draft.brandId && !draft.brandNone ? 'Não informada. Digite para buscar ou criar.' : undefined}>
      {(p) => (
        <div className="relative">
          <input {...p} value={typing ? q : shown} disabled={disabled} maxLength={60} placeholder="Buscar ou criar marca" autoComplete="off"
            role="combobox" aria-expanded={typing} aria-controls={`${p.id}-lista`}
            onChange={(e) => { setQ(e.target.value); setError(null); setExisting(null) }}
            onKeyDown={(e) => { if (e.key === 'Escape') setQ(null) }}
            className={inputClass} />
          {typing ? (
            <ul id={`${p.id}-lista`} role="listbox" aria-label="Marcas" className="absolute z-20 mt-1 max-h-64 w-full overflow-auto rounded-md border border-border bg-card p-1 shadow-md">
              <li role="option" aria-selected={draft.brandNone}>
                <button type="button" onClick={() => choose({ brandId: null, brandName: null, brandNone: true })} className="w-full rounded px-2 py-2 text-left text-sm hover:bg-muted">{BRAND_NONE}</button>
              </li>
              {brands.isPending ? <li className="px-2 py-2 text-sm text-muted-foreground">Buscando…</li> : null}
              {brands.isError ? <li className="px-2 py-2 text-sm text-crit-ink">Não foi possível buscar as marcas. Tente de novo.</li> : null}
              {brands.isSuccess && list.length === 0 && !q?.trim() ? <li className="px-2 py-2 text-sm text-muted-foreground">{NO_BRANDS}</li> : null}
              {list.map((b) => (
                <li key={b.id} role="option" aria-selected={b.id === draft.brandId}>
                  <button type="button" onClick={() => choose({ brandId: b.id, brandName: b.name, brandNone: false })} className="w-full rounded px-2 py-2 text-left text-sm hover:bg-muted">{b.name}</button>
                </li>
              ))}
              {canEdit && q?.trim() && !exact ? (
                <li role="option" aria-selected={false}>
                  <button type="button" onClick={() => void create()} className="w-full rounded px-2 py-2 text-left text-sm font-semibold text-primary hover:bg-muted">Criar a marca &quot;{cleanBrand(q)}&quot;</button>
                </li>
              ) : null}
            </ul>
          ) : null}
          {existing ? (
            <button type="button" onClick={() => choose({ brandId: existing.id, brandName: existing.name, brandNone: false })} className="mt-1 text-sm font-semibold text-primary">
              Usar esta: {existing.name}
            </button>
          ) : null}
        </div>
      )}
    </Field>
  )
}

/**
 * "Embalagem para envio" e "Descrição de venda" (CA 5 a 10 e 14): seções recolhidas com o resumo; nada obrigatório no cadastro. Na variação, a
 * embalagem vazia vale a do principal e a descrição é a do principal (só leitura). No kit, a caixa é a do conjunto.
 */
export function SaleDataBlocks({ draft, onChange, sale, variant, kit, saleName, disabled }: {
  draft: SaleDraft
  onChange: (d: SaleDraft) => void
  sale: ProductSaleDataView | null | undefined
  variant: boolean
  kit: boolean
  saleName: string
  disabled?: boolean
}) {
  const pkg = readPackage(draft.pkg)
  const days = readDays(draft.days)
  const inherited = variant && !pkg.values && !pkg.error
  const summaryPackage = pkg.values ?? (inherited ? sale?.effectivePackage ?? null : null)
  const summaryDays = days.value ?? (variant ? sale?.effectiveManufacturingDays ?? null : null)
  const summary = packageSummary(summaryPackage, summaryDays)
  const hint = conversionHint(draft.pkg.weight, draft.pkg.unit)
  const setPkg = (patch: Partial<PackageDraft>) => onChange({ ...draft, pkg: { ...draft.pkg, ...patch } })
  const fieldError = (f: keyof PackageDraft) => (pkg.error?.field === f ? pkg.error.message : undefined)
  const description = variant ? (sale?.saleDescription ?? '') : draft.description
  const warnings = [...contactWarnings('O nome de venda', saleName), ...contactWarnings('A descrição', description)]
  const side = (label: string, f: 'height' | 'width' | 'length') => (
    <Field label={label} size="sm" error={fieldError(f)}>
      {(p) => <input {...p} value={draft.pkg[f]} inputMode="decimal" maxLength={7} placeholder={inherited ? 'Igual ao principal' : 'cm'}
        onChange={(e) => setPkg({ [f]: e.target.value })} className={`${inputClass} tabular-nums`} />}
    </Field>
  )

  return (
    <div className="space-y-3">
      <details className="rounded-md border border-border bg-card p-3" data-testid="embalagem">
        <summary className="cursor-pointer text-sm font-semibold">
          <span className="inline-flex items-center">Embalagem para envio<Dica texto={SALE_DICAS.embalagem} nome="Embalagem para envio" /></span>
          <span className="ml-2 font-normal text-muted-foreground tabular-nums">{inherited && summaryPackage ? `Igual ao produto principal · ${summary}` : summary}</span>
        </summary>
        <fieldset disabled={disabled} className="mt-3 space-y-3">
          {kit ? <p className="text-sm text-muted-foreground">No kit, informe a caixa do conjunto: o sistema não soma a embalagem dos componentes.</p> : null}
          {inherited ? <p className="text-sm text-muted-foreground">Vazio: vale a embalagem do produto principal. Preencha só se a caixa desta variação for outra.</p> : null}
          <FormGrid>
            <Field label="Peso bruto" size="sm" error={fieldError('weight')} hint={hint ?? undefined} hintLive>
              {(p) => <input {...p} value={draft.pkg.weight} inputMode="decimal" maxLength={10} placeholder={inherited ? 'Igual ao principal' : draft.pkg.unit}
                onChange={(e) => setPkg({ weight: e.target.value })} className={`${inputClass} tabular-nums`} />}
            </Field>
            <Field label="Unidade do peso" size="sm">
              {(p) => (
                <select {...p} value={draft.pkg.unit} onChange={(e) => setPkg({ unit: e.target.value as WeightUnit })} className={inputClass}>
                  <option value="g">gramas (g)</option>
                  <option value="kg">quilos (kg)</option>
                </select>
              )}
            </Field>
            {side('Altura (cm)', 'height')}
            {side('Largura (cm)', 'width')}
            {side('Comprimento (cm)', 'length')}
            <Field label="Prazo de fabricação (dias)" size="sm" dica={SALE_DICAS.prazo} error={days.error}
              hint={variant && draft.days === '' && sale?.effectiveManufacturingDays != null ? `Igual ao principal: ${sale.effectiveManufacturingDays} dias.` : 'Vazio: não informado.'}>
              {(p) => <input {...p} value={draft.days} inputMode="numeric" maxLength={3} onChange={(e) => onChange({ ...draft, days: e.target.value.replace(/\D/g, '') })} className={`${inputClass} tabular-nums`} />}
            </Field>
          </FormGrid>
          {isUnrealistic(pkg.values) ? <p role="status" className="text-sm font-medium text-warn-ink">{UNREALISTIC}</p> : null}
        </fieldset>
      </details>

      <details className="rounded-md border border-border bg-card p-3" data-testid="descricao">
        <summary className="cursor-pointer text-sm font-semibold">
          <span className="inline-flex items-center">Descrição de venda<Dica texto={SALE_DICAS.descricao} nome="Descrição de venda" /></span>
          <span className="ml-2 font-normal text-muted-foreground">{description.trim() ? `${description.trim().length.toLocaleString('pt-BR')} caracteres` : 'Não informada'}</span>
        </summary>
        <div className="mt-3 space-y-2">
          {variant ? (
            <>
              <p className="text-xs text-muted-foreground">Vem do produto principal.</p>
              {/* Sempre como texto: nunca interpretado como HTML (CA 10). */}
              <p className="whitespace-pre-wrap text-sm">{description || 'Não informada.'}</p>
            </>
          ) : (
            <Field label="Descrição de venda" hint={`${draft.description.length.toLocaleString('pt-BR')} de 5.000 caracteres. Texto simples: as quebras de linha ficam; formatação, não.`} hintLive>
              {(p) => <textarea {...p} value={draft.description} rows={8} maxLength={DESCRIPTION_MAX} disabled={disabled}
                onChange={(e) => onChange({ ...draft, description: e.target.value })} className={`${inputClass} min-h-40`} />}
            </Field>
          )}
        </div>
      </details>

      {warnings.length > 0 ? (
        <ul aria-label="Avisos do produto" className="space-y-1">
          {warnings.map((w) => <li key={w} role="status" className="text-sm font-medium text-warn-ink">{w}</li>)}
        </ul>
      ) : null}
    </div>
  )
}
