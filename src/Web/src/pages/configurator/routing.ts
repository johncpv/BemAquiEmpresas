import type { RoutingRuleDoc, SimRouting } from '@/api/generated/model'

/** Limite de regras de roteiro (uma por letra, A a Z). */
export const MAX_ROUTING_RULES = 26

/** Horas com até 2 casas, no padrão brasileiro. */
export const hoursText = (value: number) => new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 2 }).format(value)

export interface RoutingStepRow {
  code: string
  name: string | null
  /** Posição da regra da letra em `rules`, ou `null` sem regra. */
  ruleIndex: number | null
}

/**
 * As linhas da aba Roteiro (CFG-06 CA 1): as etapas do roteiro de referência, na ordem dele, cada uma com a regra da letra (se houver), e depois as regras
 * cujas letras o roteiro de referência não tem (ficam guardadas e só valem em roteiro com a mesma letra).
 */
export function routingStepsOf(reference: { codes: readonly string[]; stepNames: readonly string[] } | null, rules: readonly RoutingRuleDoc[]): RoutingStepRow[] {
  const indexOf = new Map(rules.map((r, i) => [r.code ?? '', i]))
  const rows: RoutingStepRow[] = (reference?.codes ?? []).map((code, i) => ({ code, name: reference?.stepNames[i] ?? null, ruleIndex: indexOf.get(code) ?? null }))
  const seen = new Set(rows.map((r) => r.code))
  rules.forEach((r, i) => { const code = r.code ?? ''; if (!seen.has(code)) rows.push({ code, name: r.stepLabel ?? null, ruleIndex: i }) })
  return rows
}

/** Letras com regra que o roteiro de referência não tem (aviso na aba; sem roteiro escolhido, nenhum aviso). */
export function rulesOutsideReference(rules: readonly RoutingRuleDoc[], reference: { codes: readonly string[] } | null): string[] {
  if (!reference) return []
  const codes = new Set(reference.codes)
  return rules.map((r) => r.code ?? '').filter((c) => !codes.has(c))
}

/** Total de horas das etapas que entram na simulação (só as com horas conhecidas). */
export function simulatedHours(routing: SimRouting | null | undefined): number | null {
  const steps = (routing?.steps ?? []).filter((s) => s.included !== false && s.hours != null)
  return steps.length === 0 ? null : steps.reduce((sum, s) => sum + (s.hours ?? 0), 0)
}
