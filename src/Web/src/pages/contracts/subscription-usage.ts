import type { ManualUsageInput, SubscriptionUsageOverview, SubscriptionUsageView } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'
import { monthLabel, toMonth } from './subscription-migration'

/** Dicas da seção "Quantidade por mês" (REC-01g). */
export const USAGE_DICAS = {
  competencia: 'Mês calendário da cobrança (do dia 1 ao último dia). O título da assinatura sai uma vez por mês, com uma linha por item.',
  variacao: 'Quando o valor do mês muda mais que o limite da empresa em relação ao último mês já cobrado ou confirmado, o título espera alguém confirmar a quantidade.',
  ultima: 'Mês sem quantidade informada cobra a última quantidade que valeu.',
  cobrancaErp: 'Ligada, o ERP gera o título de cada mês desta assinatura, sem cobrar meses passados. Desligada, quem cobra é o aplicativo. Ligue só se o aplicativo não emitir o mesmo título, para o cliente não pagar em dobro.',
}

/** Revisão A1: rótulo da cobrança pelo ERP da assinatura do aplicativo (opt-in). */
export const billingByErpLabel = (on: boolean) => (on ? 'Ligada' : 'Desligada: o aplicativo cobra')

/** Situação do uso: informado, aguardando confirmação (variação acima do limite), confirmado ou sem envio (vale a última). */
export function usageStatus(u: SubscriptionUsageView): { label: string; tone: StatusTone } {
  if (u.billed) return { label: 'Cobrado', tone: 'ok' }
  switch (u.status) {
    case 'PendingConfirmation': return { label: 'Aguardando confirmação', tone: 'warn' }
    case 'Confirmed': return { label: 'Confirmado', tone: 'ok' }
    case 'Reported': return { label: 'Informado', tone: 'info' }
    default: return { label: 'Vale a última quantidade', tone: 'neutral' }
  }
}

export function usageSourceLabel(u: SubscriptionUsageView): string | null {
  if (u.source === 'App') return 'pelo aplicativo'
  if (u.source === 'Manual') return 'à mão'
  return null
}

/** Variação em texto, com sinal ("+25%", "−10%"); nula sem valor anterior. */
export function variationText(pct: number | null | undefined): string | null {
  if (pct === null || pct === undefined) return null
  const rounded = Math.round(pct * 10) / 10
  const text = Math.abs(rounded).toLocaleString('pt-BR', { maximumFractionDigits: 1 })
  return `${rounded > 0 ? '+' : rounded < 0 ? '−' : ''}${text}%`
}

export const competenceLabel = (iso: string) => monthLabel(toMonth(iso))

export interface UsageDraft { month: string; quantities: Record<string, string> }

/**
 * Rascunho do "Informar quantidade" (padrão propositivo): a próxima competência aberta e, por item, a quantidade que vale nela hoje (a do uso mais recente
 * até o mês, senão a contratada). Nada é digitado duas vezes.
 */
export function initialUsageDraft(o: SubscriptionUsageOverview): UsageDraft {
  const month = o.nextCompetence ? toMonth(o.nextCompetence) : ''
  const quantities: Record<string, string> = {}
  for (const item of o.items) quantities[item.id] = String(item.quantity)
  const valid = o.periods
    .filter((p) => p.id && p.status !== 'PendingConfirmation' && (!month || toMonth(p.competence) <= month))
    .sort((a, b) => a.competence.localeCompare(b.competence))
  for (const p of valid) for (const line of p.lines) quantities[line.subscriptionItemId] = String(line.quantity)
  return { month, quantities }
}

/** Valida e monta o envio: quantidade inteira de 0 a 1.000.000 por item. Erro por item, em PT-BR. */
export function usageDraftState(o: SubscriptionUsageOverview, d: UsageDraft): { errors: Record<string, string>; input: ManualUsageInput | null; amount: number } {
  const errors: Record<string, string> = {}
  if (!/^\d{4}-\d{2}$/.test(d.month)) errors.month = 'Escolha o mês.'
  const items = []
  let cents = 0
  for (const item of o.items) {
    const raw = (d.quantities[item.id] ?? '').trim()
    const quantity = Number(raw)
    if (raw === '' || !Number.isInteger(quantity) || quantity < 0 || quantity > 1_000_000) {
      errors[item.id] = 'Informe um número inteiro de 0 a 1.000.000.'
      continue
    }
    items.push({ subscriptionItemId: item.id, quantity })
    cents += Math.round(quantity * item.unitPrice * 100)
  }
  return { errors, input: Object.keys(errors).length === 0 ? { items } : null, amount: cents / 100 }
}
