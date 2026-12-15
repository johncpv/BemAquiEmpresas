import { describe, expect, it } from 'vitest'
import type { ConfigurationLineView, QuestionDoc } from '@/api/generated/model'
import { QuestionKind } from '@/api/generated/model'
import { adjustmentText, answersFromMemorial, firstProblemTarget, memorialAnswers, memorialChips, requestNextStep, statusChip, tabOf } from './memorial'

const question = (over: Partial<QuestionDoc>): QuestionDoc => ({
  id: 'q', key: 'largura_mm', label: 'Largura', kind: QuestionKind.Decimal, isRequired: true, answeredBy: 'Sales', isCommercial: false, inSpecification: true, checkOnQuality: false, ...over,
}) as QuestionDoc

const line = (over: Partial<ConfigurationLineView>): ConfigurationLineView => ({
  id: 'l1', sequence: 1, group: null, item: { id: 'i1', code: 'PERF', name: 'Perfil', unitCode: 'M', isActive: true }, quantity: 14, scrapPct: 0, source: 'Rule', pending: 'None',
  pendingReason: null, isAdjusted: true, overrideReason: 'Perda', originalItem: { id: 'i1', code: 'PERF', name: 'Perfil', unitCode: 'M', isActive: true }, originalQuantity: 12,
  originalPending: 'None', isRemoved: false, whyIds: null, ...over,
}) as ConfigurationLineView

describe('memorial de cálculo (CFG-03a)', () => {
  it('mostra o calculado ao lado do ajuste, a exclusão e a linha incluída', () => {
    expect(adjustmentText(line({}))).toBe('Calculado 12 → Ajustado 14')
    expect(adjustmentText(line({ originalQuantity: null, originalPending: 'Consult' }))).toBe('Calculado Fora das regras → Ajustado 14')
    expect(adjustmentText(line({ isRemoved: true }))).toBe('Calculado 12 → Excluída')
    expect(adjustmentText(line({ source: 'Manual', originalItem: null, originalQuantity: null }))).toBe('Incluída à mão')
    expect(adjustmentText(line({ isAdjusted: false }))).toBeNull()
    expect(adjustmentText(line({ item: { id: 'i2', code: 'PERF2', name: 'Perfil 2', unitCode: 'M', isActive: true } }))).toBe('Calculado 12 (PERF) → Ajustado 14 (PERF2)')
  })

  it('deixa as medidas da Engenharia em branco para virarem "Estimado" e devolve as gravadas sem as estimadas', () => {
    const q = [question({ defaultValue: '1000' }), question({ key: 'altura_mm', label: 'Altura', answeredBy: 'Engineering', defaultValue: '2100', isRequired: false })]
    expect(memorialAnswers(q)).toEqual({ largura_mm: '1000', altura_mm: '' })
    const back = answersFromMemorial(q, {
      answers: [{ key: 'largura_mm', label: 'Largura', value: '1250.5', raw: '1250.5', unit: 'mm', estimated: false, answeredBy: 'Sales' }, { key: 'altura_mm', label: 'Altura', value: '2100', raw: '2100', unit: 'mm', estimated: true, answeredBy: 'Engineering' }],
      estimatedKeys: ['altura_mm'],
    })
    expect(back).toEqual({ largura_mm: '1250,5', altura_mm: '' })
  })

  it('situação, selos, aba padrão e o primeiro problema', () => {
    expect(statusChip({ status: 'Validated', validatedByName: 'Ana' }).label).toBe('Validado por Ana')
    expect(statusChip({ status: 'Suggested', validatedByName: null }).label).toBe('Sugestão a validar')
    expect(memorialChips({ hasPending: true, usesUnvalidated: true, rulesOutdated: true, blocked: true }).map((c) => c.label))
      .toEqual(['Não pode seguir', 'Regras desatualizadas', 'Com pendência', 'Usa valor a validar'])
    expect(tabOf(undefined).api).toBe('to_validate')
    expect(tabOf('todos').api).toBe('all')
    expect(firstProblemTarget([{ kind: 'line', lineId: 'abc' }])).toBe('linha-abc')
    expect(firstProblemTarget([{ kind: 'product' }])).toBe('memorial-produto')
    expect(firstProblemTarget([])).toBe('memorial-topo')
  })
})

describe('próximo passo do pedido de validação (CFG-03c)', () => {
  it('memorial de orçamento com pedido leva de volta ao orçamento; os outros não', () => {
    expect(requestNextStep({ origin: 'Quote', validationRequestedAt: '2026-12-05T10:00:00Z' })).toEqual({ label: 'Voltar ao orçamento' })
    expect(requestNextStep({ origin: 'Quote', validationRequestedAt: null })).toBeNull()
    expect(requestNextStep({ origin: 'Standalone', validationRequestedAt: '2026-12-05T10:00:00Z' })).toBeNull()
  })
})
