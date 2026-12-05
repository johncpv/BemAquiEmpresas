import { describe, expect, it } from 'vitest'
import type { SupplyModeBatchPreview } from '@/api/generated/model'
import { supplyBatchCopy } from './supply-mode'

const preview = (over: Partial<SupplyModeBatchPreview>): SupplyModeBatchPreview => ({
  supplyMode: 'Make', total: 3, willChange: 3, alreadyThere: 0, linesLeaving: 0, linesStaying: 0, requestNumbers: [], lines: [], ...over,
})

describe('"Marcar como fabricado / comprado" em lote (CFG-05a CA 3)', () => {
  it('a prévia de Fabricado diz de quais solicitações as linhas saem e quantas ficam', () => {
    const copy = supplyBatchCopy('Make', preview({ linesLeaving: 2, linesStaying: 1, requestNumbers: ['SC-2026-0001', 'SC-2026-0002'] }), 3)
    expect(copy.title).toBe('Marcar 3 itens como fabricado?')
    expect(copy.requests).toContain('SC-2026-0001, SC-2026-0002')
    expect(copy.requests).toContain('1 linha continua')
  })

  it('comprado não fala de solicitação e o botão repete o verbo', () => {
    const copy = supplyBatchCopy('Buy', preview({ supplyMode: 'Buy', willChange: 1 }), 1)
    expect(copy.requests).toBeNull()
    expect(copy.verb).toBe('Marcar como comprado')
    expect(copy.title).toBe('Marcar 1 item como comprado?')
  })

  it('sem mudança ou acima de 500 itens a confirmação fica pendente', () => {
    expect(supplyBatchCopy('Make', preview({ willChange: 0, alreadyThere: 2 }), 2).preconditions.some((p) => !p.ok)).toBe(true)
    expect(supplyBatchCopy('Make', null, 501).preconditions[0].text).toContain('limite é 500')
    expect(supplyBatchCopy('Make', null, 3).preconditions.some((p) => !p.ok)).toBe(true)
    expect(supplyBatchCopy('Make', null, 3, true).preconditions.map((p) => p.text).join(' ')).toContain('Não foi possível calcular')
    expect(supplyBatchCopy('Make', preview({}), 3).preconditions.every((p) => p.ok)).toBe(true)
  })
})
