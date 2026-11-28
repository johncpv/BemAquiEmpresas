import { describe, expect, it } from 'vitest'
import { retroactiveDaysError, riskDaysError } from './stage-risk'

describe('prazos do projeto de serviço', () => {
  it('aceita o Em risco de 0 a 30 dias', () => {
    expect(riskDaysError('0')).toBeUndefined()
    expect(riskDaysError('30')).toBeUndefined()
    expect(riskDaysError('31')).toBe('Informe de 0 a 30 dias.')
  })

  it('aceita o prazo retroativo das horas de 0 a 31 dias', () => {
    expect(retroactiveDaysError('0')).toBeUndefined()
    expect(retroactiveDaysError('31')).toBeUndefined()
    expect(retroactiveDaysError('32')).toBe('Informe de 0 a 31 dias.')
    expect(retroactiveDaysError('')).toBe('Informe de 0 a 31 dias.')
  })
})
