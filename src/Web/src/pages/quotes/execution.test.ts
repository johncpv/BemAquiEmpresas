import { describe, expect, it } from 'vitest'
import type { QuoteAffectedMilestone } from '@/api/generated/model'
import { kindChangeNotice, LABOR_COST_NOTICE, pendingRemaps, remapComplete, remapInput } from './execution'

const affected = (id: string, stageCode = 'K'): QuoteAffectedMilestone => ({ id, sequence: 1, description: 'Kickoff', percent: 30, stageCode, stageName: 'Kickoff' })

describe('Como será executado (EXE-05b)', () => {
  it('avisa quando o tipo muda, com o motivo', () => {
    expect(kindChangeNotice('Service', { kind: 'Fabrication', kindReason: 'o item "Servidor" não é serviço' })).toBe('O tipo mudou para Fabricação porque o item "Servidor" não é serviço.')
    expect(kindChangeNotice('Service', { kind: 'Service', kindReason: 'todos os itens são serviço' })).toBeNull()
    expect(kindChangeNotice(null, { kind: 'Service', kindReason: 'todos os itens são serviço' })).toBeNull()
  })

  it('exige uma escolha completa por marco afetado', () => {
    expect(remapComplete(undefined)).toBe(false)
    expect(remapComplete({ action: 'Stage' })).toBe(false)
    expect(remapComplete({ action: 'Stage', stageCode: 'T' })).toBe(true)
    expect(remapComplete({ action: 'Date' })).toBe(false)
    expect(remapComplete({ action: 'Delivered' })).toBe(true)
    const list = [affected('a'), affected('b')]
    expect(pendingRemaps(list, { a: { action: 'Remove' } }).map((m) => m.id)).toEqual(['b'])
  })

  it('monta as escolhas só com o campo da ação', () => {
    expect(remapInput([affected('a'), affected('b')], { a: { action: 'Stage', stageCode: 'T', dueDate: '2026-12-01' }, b: { action: 'Date', stageCode: 'X', dueDate: '2026-12-01' } })).toEqual([
      { milestoneId: 'a', action: 'Stage', stageCode: 'T', dueDate: null },
      { milestoneId: 'b', action: 'Date', stageCode: null, dueDate: '2026-12-01' },
    ])
  })

  it('avisa que o orçado usa o custo-hora de hoje', () => {
    expect(LABOR_COST_NOTICE).toBe('O orçado usa o custo-hora de hoje. O realizado usa o custo do dia em que as horas forem lançadas.')
  })
})
