import { describe, expect, it } from 'vitest'
import { amendmentDescription, causeText, changeText, hasNewerMemorial, lineQuantityText, rulesText } from './memorial-revision'

const change = (label: string, before: string | null, after: string | null, unit: string | null = 'mm') => ({ key: label, label, before, after, unit })

describe('revisão do memorial depois da visita técnica', () => {
  it('descreve a mudança comercial com os dois valores e a unidade', () => {
    expect(changeText(change('Largura', '1000', '1500'))).toBe('Largura: 1000 mm → 1500 mm')
    expect(changeText(change('Acabamento', null, 'Pintura', null))).toBe('Acabamento: — → Pintura')
  })

  it('monta a descrição do aditivo sem valor nem prazo e cabe em 500 caracteres', () => {
    const text = amendmentDescription('CFG-2026-0001', 2, [change('Largura', '1000', '1500')])
    expect(text).toBe('Memorial CFG-2026-0001 rev. 2 (medidas da visita técnica) muda o que foi vendido: Largura: 1000 mm → 1500 mm.')
    const many = amendmentDescription('CFG-2026-0001', 2, Array.from({ length: 80 }, (_, i) => change(`Medida ${i}`, '1000', '1500')))
    expect(many.length).toBeLessThanOrEqual(500)
    expect(many.endsWith('…')).toBe(true)
  })

  it('separa as regras das respostas', () => {
    expect(rulesText({ rulesChanged: true, againstRulesRevision: 2, rulesRevision: 3 })).toBe('Regras do configurador: rev. 2 → rev. 3')
    expect(rulesText({ rulesChanged: false, againstRulesRevision: 3, rulesRevision: 3 })).toBeNull()
    expect(causeText('rules')).toContain('regras do configurador, não das respostas')
    expect(causeText('desconhecida')).toBe('Nada mudou.')
  })

  it('mostra a quantidade antes e depois da linha', () => {
    expect(lineQuantityText({ before: 10, after: 12, unitCode: 'un' })).toBe('10 → 12 un')
    expect(lineQuantityText({ before: null, after: 1.5, unitCode: 'm' })).toBe('— → 1,5 m')
  })

  it('só avisa BOM de revisão mais velha do mesmo memorial', () => {
    expect(hasNewerMemorial({ number: 'CFG-1', revision: 0 }, { number: 'CFG-1', revision: 1 })).toBe(true)
    expect(hasNewerMemorial({ number: 'CFG-1', revision: 1 }, { number: 'CFG-1', revision: 1 })).toBe(false)
    expect(hasNewerMemorial({ number: 'CFG-2', revision: 0 }, { number: 'CFG-1', revision: 3 })).toBe(false)
    expect(hasNewerMemorial(null, { number: 'CFG-1', revision: 3 })).toBe(false)
  })
})
