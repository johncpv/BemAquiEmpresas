import { describe, expect, it } from 'vitest'
import { clockText, dayTitle, elapsedNow, needsManualFix, shiftWeek } from './my-time'

describe('cronômetro e Minhas horas (EXE-04b)', () => {
  it('acha a segunda da semana e navega entre semanas', () => {
    expect(shiftWeek('2026-11-28', 0)).toBe('2026-11-23')
    expect(shiftWeek('2026-11-29', 0)).toBe('2026-11-23')
    expect(shiftWeek('2026-11-23', -1)).toBe('2026-11-16')
    expect(shiftWeek('2026-11-28', 1)).toBe('2026-11-30')
  })

  it('o visor parte do tempo do servidor e anda pelo relógio local entre as consultas', () => {
    expect(elapsedNow(300, 1_000, 61_000)).toBe(360)
    expect(elapsedNow(0, 5_000, 1_000)).toBe(0)
    expect(clockText(309)).toBe('0:05:09')
    expect(clockText(13 * 3600)).toBe('13:00:00')
  })

  it('pede correção à mão só quando passou de 24 h ou o dia estourou', () => {
    expect(needsManualFix('TooLong')).toBe(true)
    expect(needsManualFix('DayLimit')).toBe(true)
    expect(needsManualFix('Recorded')).toBe(false)
    expect(needsManualFix('TooShort')).toBe(false)
  })

  it('título do dia', () => {
    expect(dayTitle('2026-11-23')).toBe('Seg, 23/11')
  })
})
