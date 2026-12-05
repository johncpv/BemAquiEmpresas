import { describe, expect, it } from 'vitest'
import type { RoutingRuleDoc, SimRouting } from '@/api/generated/model'
import { routingStepsOf, rulesOutsideReference, simulatedHours } from './routing'

const rule = (code: string, stepLabel: string | null = null): RoutingRuleDoc => ({ id: `r-${code}`, code, stepLabel })

describe('aba Roteiro (CFG-06)', () => {
  const reference = { codes: ['A', 'B', 'C'], stepNames: ['Corte', 'Dobra', 'Pintura'] }

  it('lista as etapas do roteiro na ordem e liga cada regra pela letra', () => {
    const rows = routingStepsOf(reference, [rule('C'), rule('A')])
    expect(rows.map((r) => [r.code, r.name, r.ruleIndex])).toEqual([['A', 'Corte', 1], ['B', 'Dobra', null], ['C', 'Pintura', 0]])
  })

  it('mostra no fim a regra cuja letra o roteiro não tem e avisa', () => {
    const rules = [rule('A'), rule('Z', 'Embalagem')]
    expect(routingStepsOf(reference, rules).at(-1)).toEqual({ code: 'Z', name: 'Embalagem', ruleIndex: 1 })
    expect(rulesOutsideReference(rules, reference)).toEqual(['Z'])
    expect(rulesOutsideReference(rules, null)).toEqual([])
  })

  it('soma só as horas calculadas das etapas que entram', () => {
    const routing = {
      steps: [
        { ruleId: '1', code: 'A', included: true, hours: 1.5, pending: 'None' },
        { ruleId: '2', code: 'B', included: false, hours: 4, pending: 'None' },
        { ruleId: '3', code: 'C', included: true, hours: 2, pending: 'None' },
      ],
    } as unknown as SimRouting
    expect(simulatedHours(routing)).toBe(3.5)
    expect(simulatedHours(null)).toBeNull()
  })
})
