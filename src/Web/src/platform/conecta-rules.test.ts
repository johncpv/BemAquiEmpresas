import { describe, expect, it } from 'vitest'
import { isConfirmationExpired } from './conecta-rules'

describe('isConfirmationExpired (INT-05, revisão B1)', () => {
  const now = new Date('2026-11-30T12:00:00Z')

  it('só vence pendente com o prazo passado', () => {
    expect(isConfirmationExpired({ status: 'Pending', confirmBefore: '2026-11-30T11:59:00Z' }, now)).toBe(true)
    expect(isConfirmationExpired({ status: 'Pending', confirmBefore: '2026-11-30T12:05:00Z' }, now)).toBe(false)
    expect(isConfirmationExpired({ status: 'Active', confirmBefore: '2026-11-30T11:59:00Z' }, now)).toBe(false)
    expect(isConfirmationExpired({ status: 'Pending', confirmBefore: null }, now)).toBe(false)
  })
})
