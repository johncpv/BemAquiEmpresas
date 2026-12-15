import { describe, expect, it } from 'vitest'
import { checkChip, competenceLabel, daysWithoutText, deadlineError, isAnchor, missingText, severityTone } from './partner-health'

const money = (v: number) => `R$ ${v.toFixed(2)}`

describe('saúde da integração (INT-15)', () => {
  it('conferência mostra "Confere" ou a diferença em valor (CA 5)', () => {
    expect(checkChip({ state: 'Ok', difference: 0 }, money)).toEqual({ chip: 'Confere', tone: 'ok' })
    expect(checkChip({ state: 'Difference', difference: 12.5 }, money)).toEqual({ chip: 'Diferença de R$ 12.50', tone: 'crit' })
    expect(checkChip({ state: 'Difference', difference: null }, money).chip).toBe('Diferença')
    expect(checkChip({ state: 'NotSent' }, money).chip).toBe('Não enviado')
    expect(checkChip({ state: 'Unavailable' }, money).chip).toBe('Sem dado ainda')
  })

  it('"Falta o lote de dd/mm" com os demais dias resumidos (CA 2)', () => {
    expect(missingText([])).toBeNull()
    expect(missingText(['2026-11-09'])).toBe('Falta o lote de 09/11')
    expect(missingText(['2026-11-09', '2026-11-10'])).toBe('Falta o lote de 09/11 e de mais 1 dia')
    expect(missingText(['2026-11-09', '2026-11-10', '2026-11-11'])).toBe('Falta o lote de 09/11 e de mais 2 dias')
    expect(daysWithoutText(0)).toBeNull()
    expect(daysWithoutText(1)).toBe('1 dia útil sem lote')
    expect(daysWithoutText(3)).toBe('3 dias úteis sem lote')
  })

  it('prazo do lote só de 1 a 10 dias úteis', () => {
    expect(deadlineError('2')).toBeNull()
    expect(deadlineError('10')).toBeNull()
    expect(deadlineError('0')).not.toBeNull()
    expect(deadlineError('11')).not.toBeNull()
    expect(deadlineError('1.5')).not.toBeNull()
  })

  it('gravidade usa cor semântica e link âncora fica na própria aba', () => {
    expect(severityTone('Critical')).toBe('crit')
    expect(severityTone('Warning')).toBe('warn')
    expect(severityTone('Info')).toBe('info')
    expect(isAnchor('#ultimas-recusas')).toBe(true)
    expect(isAnchor('/app/financeiro/liquidacoes')).toBe(false)
    expect(competenceLabel('2026-11')).toBe('11/2026')
    expect(competenceLabel(null)).toBeNull()
  })
})
