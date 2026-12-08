import type { PartnerLimitInput, PartnerLimitView } from '@/api/generated/model'
import { formatBrDecimal, parseBrDecimal } from '@/lib/decimal'

/** Aba da página do aplicativo (INT-18 CA 1); o link da pauta e do aviso abre direto nela. */
export const LIMITS_TAB = 'limites-de-baixa'

/** Textos das dicas da seção (CA 4). */
export const LIMIT_DICAS = {
  teto: 'Até quanto o aplicativo pode dar baixa, cancelar ou reduzir sozinho por dia. Passou do teto, a operação para na fila "Baixas de aplicativos" do Financeiro até alguém aprovar. O título não muda enquanto espera.',
  p95: 'Em 95% dos dias dos últimos 3 meses o aplicativo ficou abaixo deste número. Dias atípicos (um mutirão de cobrança, por exemplo) não puxam a sugestão para cima.',
  alcada: 'Afrouxar o teto (subir um limite ou desligar) pede quem aprova em Caixa e pagamentos. Apertar, qualquer um que altera os limites pode.',
} as const

export interface LimitForm {
  enabled: boolean
  dailyCount: string
  dailyAmount: string
  singleAmount: string
}

/** Formulário a partir da seção; com `?sugestao=1` (link da pauta e do aviso de 80%, CA 19), já vem com a sugestão nos campos. */
export function formFrom(view: PartnerLimitView, useSuggestion: boolean): LimitForm {
  const s = useSuggestion ? view.suggestion : null
  return {
    enabled: view.enabled,
    dailyCount: String(s?.dailyCount ?? view.dailyCount),
    dailyAmount: money(s?.dailyAmount ?? view.dailyAmount),
    singleAmount: money(s?.singleAmount ?? view.singleAmount),
  }
}

function money(value: number | null | undefined): string {
  return value == null ? '' : formatBrDecimal(value.toFixed(2), 2)
}

/** Erros por campo (CA 11): quantidade inteira de 1 a 100.000; valores maiores que zero e o de uma baixa até o do dia. */
export function limitErrors(form: LimitForm, valuesHidden: boolean): Partial<Record<keyof LimitForm, string>> {
  const errors: Partial<Record<keyof LimitForm, string>> = {}
  const count = Number(form.dailyCount)
  if (!Number.isInteger(count) || count < 1 || count > 100_000) errors.dailyCount = 'Informe de 1 a 100.000 baixas por dia.'
  if (valuesHidden) return errors
  const daily = parseBrDecimal(form.dailyAmount, 2)
  const single = parseBrDecimal(form.singleAmount, 2)
  if (daily === null || Number(daily) <= 0) errors.dailyAmount = 'Informe o valor do dia, maior que zero.'
  if (single === null || Number(single) <= 0) errors.singleAmount = 'Informe o valor de uma baixa, maior que zero.'
  else if (daily !== null && Number(single) > Number(daily)) errors.singleAmount = 'O valor de uma baixa não pode passar do valor do dia.'
  return errors
}

/** Corpo do PUT: sem `finance.view`, os valores não vão (o servidor mantém os que estão). */
export function toInput(form: LimitForm, valuesHidden: boolean): PartnerLimitInput {
  const amount = (text: string) => (valuesHidden ? null : Number(parseBrDecimal(text, 2)))
  return { enabled: form.enabled, dailyCount: Number(form.dailyCount), dailyAmount: amount(form.dailyAmount), singleAmount: amount(form.singleAmount) }
}

/** Afrouxar (CA 30): subir qualquer limite ou desligar o teto. Igual à regra do servidor, que confere de novo. */
export function isLoosening(view: PartnerLimitView, input: PartnerLimitInput): boolean {
  if (view.enabled && !input.enabled) return true
  if (!input.enabled) return false
  if (!view.enabled) return false
  if (input.dailyCount > view.dailyCount) return true
  if (input.dailyAmount != null && view.dailyAmount != null && input.dailyAmount > view.dailyAmount) return true
  return input.singleAmount != null && view.singleAmount != null && input.singleAmount > view.singleAmount
}

/** "3 de 10 baixas hoje" (CA 5). */
export function usageText(view: PartnerLimitView, format: (value: number) => string): string {
  const count = `${view.todayCount} de ${view.dailyCount} ${view.dailyCount === 1 ? 'baixa' : 'baixas'} hoje`
  if (view.valuesHidden || view.todayAmount == null || view.dailyAmount == null) return count
  return `${count} · ${format(view.todayAmount)} de ${format(view.dailyAmount)}`
}
