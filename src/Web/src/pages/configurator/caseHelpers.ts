import type { CaseResultView, CaseRowView } from '@/api/generated/model'
import { plural } from './configurator'

/** Situação em texto da linha de um caso (nunca só cor): "Igual", "Quantidade diferente", "Falta no calculado", "Sobra no calculado" ou "Pendência diferente". */
export const CASE_SITUATION_LABEL: Record<string, string> = {
  Equal: 'Igual', QuantityDifferent: 'Quantidade diferente', MissingInCalculated: 'Falta no calculado', ExtraInCalculated: 'Sobra no calculado', Pending: 'Pendência diferente',
}

export const PENDING_LABEL: Record<string, string> = { Consult: 'Fora das regras', ToDefine: 'Valor não cadastrado', Error: 'Erro de cálculo' }

/** "3 de 4 casos de teste passando" (passo Simular do roteiro, CFG-02c CA 18). Sem rodada, só a contagem e o convite a rodar. */
export function casesSummary(total: number, passed: number | null): string {
  if (total === 0) return ''
  if (passed === null) return `${plural(total, 'caso de teste', 'casos de teste')} (rode para conferir)`
  return `${passed} de ${total} ${total === 1 ? 'caso de teste passando' : 'casos de teste passando'}`
}

/** Passo Simular: casos de teste têm prioridade sobre a contagem de cenários. */
export function simulateHintWithCases(cases: number, passed: number | null, scenarioHint: string): string {
  return cases > 0 ? casesSummary(cases, passed) : scenarioHint
}

/** O que a pessoa precisa decidir ao promover: com lista colada que difere do calculado, escolher qual vale (CA 2). */
export function needsChoice(result: Pick<CaseResultView, 'hasPasted' | 'differentRows'>): boolean {
  return result.hasPasted && result.differentRows > 0
}

export const rowDiffers = (row: Pick<CaseRowView, 'situation'>) => row.situation !== 'Equal'

/** Diferença assinada em texto brasileiro ("+0,0001", "-2"). */
export function formatDifference(value: number): string {
  if (value === 0) return '0'
  const text = Math.abs(value).toLocaleString('pt-BR', { maximumFractionDigits: 4 })
  return `${value > 0 ? '+' : '-'}${text}`
}

export const formatCaseQuantity = (value: number | null | undefined) => (value === null || value === undefined ? '—' : value.toLocaleString('pt-BR', { minimumFractionDigits: 0, maximumFractionDigits: 4 }))

/** Mensagem do 422 da liberação com os casos que falharam (a lista vem em `errors.testCases`). */
export function failingCases(fields: Record<string, string[]> | undefined): string[] {
  return fields?.testCases ?? []
}
