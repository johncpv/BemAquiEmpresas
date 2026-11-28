import type { PricingPolicyInput, PricingPolicyView } from '@/api/generated/model'
import { useNavigation } from '@/navigation/navigation-context'
import { canIn } from '@/pages/use-can'

/** Texto do Catálogo e de Parâmetros depois de configurada (PRC-01 CA 10 e 14), o mesmo do servidor. */
export const MARGIN_MOVED = 'A margem por categoria agora fica em Precificação → Política de preço.'
export const POLICY_PATH = '/app/precificacao/politica'

/**
 * Estado da Precificação para as outras telas (ADR 0055 §2): liberada, configurada (a política existe; o /me/permissions manda setupPending
 * enquanto não) e as ações do usuário.
 */
export function usePricingState() {
  const { all } = useNavigation()
  const module = all.find((m) => m.code === 'pricing')
  const released = !!module && module.released
  return { released, configured: released && !module.setupPending, canView: canIn(all, 'pricing.view'), canEdit: canIn(all, 'pricing.edit') }
}

/** Rascunho do formulário: percentuais como texto normalizado ("6.5") ou null, como o PercentInput entrega. */
export interface PolicyDraft {
  costBasis: PricingPolicyInput['costBasis']
  mode: PricingPolicyInput['mode']
  defaultPct: string | null
  taxPct: string | null
  commissionPct: string | null
  expensesPct: string | null
  rounding: PricingPolicyInput['rounding']
  minMarginPct: string | null
  costAlertPct: string | null
}

const text = (n: number | null | undefined) => (n === null || n === undefined ? null : String(n))
const num = (s: string | null) => (s === null || s.trim() === '' ? null : Number(s))

export function draftOf(view: PricingPolicyView): PolicyDraft {
  return {
    costBasis: view.costBasis, mode: view.mode, defaultPct: text(view.defaultPct), taxPct: text(view.taxPct), commissionPct: text(view.commissionPct),
    expensesPct: text(view.expensesPct), rounding: view.rounding, minMarginPct: text(view.minMarginPct), costAlertPct: text(view.costAlertPct),
  }
}

/** Corpo do PUT/preview: vazio vira 0 nas despesas (0% = como hoje) e null no % padrão e na margem mínima (sem padrão, sem mínimo). */
export function inputOf(draft: PolicyDraft, version?: number | null): PricingPolicyInput {
  return {
    costBasis: draft.costBasis, mode: draft.mode, defaultPct: num(draft.defaultPct), taxPct: num(draft.taxPct) ?? 0, commissionPct: num(draft.commissionPct) ?? 0,
    expensesPct: num(draft.expensesPct) ?? 0, rounding: draft.rounding, minMarginPct: num(draft.minMarginPct), costAlertPct: num(draft.costAlertPct) ?? 5,
    version: version ?? null,
  }
}

/** "6,5%" com até 4 casas, sem zeros à direita; "—" para vazio. */
export function formatPct(value: number | null | undefined): string {
  if (value === null || value === undefined) return '—'
  return value.toLocaleString('pt-BR', { maximumFractionDigits: 4 }) + '%'
}

/** Soma das despesas "por dentro" do rascunho (impostos + comissão + despesas), para o rótulo do exemplo. */
export function variableOf(draft: PolicyDraft): number {
  return (num(draft.taxPct) ?? 0) + (num(draft.commissionPct) ?? 0) + (num(draft.expensesPct) ?? 0)
}

/** Mensagem da 1ª configuração (CA 13): o próximo passo e o resumo da cópia do Catálogo. */
export function firstConfigurationNote(copied: number, unmatched: readonly string[]): string {
  const parts = ['Precificação já aparece no menu. Próximo passo: as exceções por categoria.']
  if (copied > 0) parts.push(copied === 1 ? '1 margem do Catálogo virou exceção.' : `${copied} margens do Catálogo viraram exceções.`)
  if (unmatched.length > 0) parts.push(`Sem categoria do Estoque com o mesmo nome: ${unmatched.join(', ')}. Crie a exceção à mão.`)
  return parts.join(' ')
}
