import type { ProductSaleDataInput, ProductSaleDataView } from '@/api/generated/model'
import { cleanDescription, DESCRIPTION_MAX, emptyPackage, readDays, readPackage, type PackageDraft } from './sale-data'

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

