import { describe, expect, it } from 'vitest'
import { barText, barTone, barWidth, defaultStage, durationError, durationInput, durationText, loggableStages, minWorkDate, parseDuration } from './time'

describe('horas por etapa (EXE-04a)', () => {
  it('lê a duração em horas e minutos, horas decimais e minutos', () => {
    expect(parseDuration('1:30')).toBe(90)
    expect(parseDuration('1,5')).toBe(90)
    expect(parseDuration('2')).toBe(120)
    expect(parseDuration('2h15')).toBe(135)
    expect(parseDuration('45min')).toBe(45)
    expect(parseDuration('45m')).toBe(45)
    expect(parseDuration('abc')).toBeNull()
    expect(parseDuration('')).toBeNull()
  })

  it('valida de 1 minuto a 24 horas', () => {
    expect(durationError(null)).toMatch(/Informe a duração/)
    expect(durationError(0)).toBe('Informe de 1 minuto a 24 horas.')
    expect(durationError(1441)).toBe('Informe de 1 minuto a 24 horas.')
    expect(durationError(1440)).toBeNull()
  })

  it('mostra a duração', () => {
    expect(durationText(90)).toBe('1 h 30 min')
    expect(durationText(45)).toBe('45 min')
    expect(durationText(480)).toBe('8 h')
    expect(durationInput(95)).toBe('1:35')
  })

  it('barra âmbar acima de 90% e vermelha acima de 100%, sempre com o número', () => {
    expect(barTone(90)).toBe('ok')
    expect(barTone(90.1)).toBe('warn')
    expect(barTone(100)).toBe('warn')
    expect(barTone(100.1)).toBe('crit')
    expect(barTone(null)).toBe('neutral')
    expect(barWidth(130)).toBe(100)
    expect(barText({ plannedHours: 8, loggedHours: 6, percent: 75 })).toBe('6 h de 8 h (75%)')
    expect(barText({ plannedHours: 0, loggedHours: 3, percent: null })).toBe('3 h lançadas (sem previsto)')
  })

  it('etapas que aceitam horas e a atual marcada', () => {
    const stages = [
      { id: 'k', status: 'Done' as const, current: false },
      { id: 't', status: 'InProgress' as const, current: true },
      { id: 'g', status: 'Waiting' as const, current: false },
    ]
    expect(loggableStages(stages, false).map((s) => s.id)).toEqual(['t'])
    expect(loggableStages(stages, true).map((s) => s.id)).toEqual(['k', 't'])
    expect(defaultStage(stages, false)).toBe('t')
    expect(defaultStage([{ id: 'g', status: 'Waiting' as const, current: true }], false)).toBe('')
  })

  it('data mínima pelo prazo retroativo', () => {
    expect(minWorkDate('2026-11-28', 7)).toBe('2026-11-21')
    expect(minWorkDate('2026-03-02', 7)).toBe('2026-02-23')
  })
})
