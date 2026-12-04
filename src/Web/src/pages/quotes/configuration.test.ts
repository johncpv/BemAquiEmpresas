import { describe, expect, it } from 'vitest'
import { answerValue, configurationChip, configurationProblems } from './configuration'

describe('configuration', () => {
  it('converte a resposta pelo tipo da pergunta', () => {
    expect(answerValue('Decimal', '1000,5')).toBe(1000.5)
    expect(answerValue('Boolean', 'true')).toBe(true)
    expect(answerValue('Text', 'azul')).toBe('azul')
    expect(answerValue('Decimal', 'abc')).toBe('abc')
  })

  it('só "block" impede seguir', () => {
    const out = configurationProblems({ problems: [{ kind: 'blocked', message: 'A' }, { kind: 'alert', message: 'B' }, { kind: 'pending', message: 'C' }, { kind: 'block', message: 'D' }] })
    expect(out.map((p) => p.blocking)).toEqual([true, false, false, true])
  })

  it('o chip diz o estado do memorial', () => {
    expect(configurationChip({ state: 'Validated', validatedByName: 'Ana' }).label).toBe('Validado por Ana')
    expect(configurationChip({ state: 'NeedsEngineering' }).label).toBe('Depende da Engenharia')
    expect(configurationChip({ state: 'Suggested' }).label).toBe('Sugestão a validar')
    expect(configurationChip({ state: 'ModuleOff' }).tone).toBe('neutral')
    expect(configurationChip({ state: 'Reconfigure' })).toEqual({ label: 'Reconfigurar', tone: 'warn' })
  })
})
