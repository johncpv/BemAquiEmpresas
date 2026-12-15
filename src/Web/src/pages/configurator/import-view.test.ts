import { describe, expect, it } from 'vitest'
import type { ImportPreview } from '@/api/generated/model'
import { MAX_FILE_BYTES, previewSummary, SITUATION_LABEL } from './import-view'

const counts = { questions: 1, constants: 5, tables: 3, calculations: 12, rules: 6, checks: 0, scenarios: 3 }

describe('prévia da importação do configurador (CFG-02e)', () => {
  it('resume o que será criado com singular e plural', () => {
    const text = previewSummary({ counts } as ImportPreview)
    expect(text).toBe('1 pergunta, 5 constantes, 3 tabelas, 12 cálculos, 6 regras de material, 0 verificações, 3 cenários')
  })

  it('cada situação de item tem rótulo e tom próprios, e só o par exato fica verde', () => {
    expect(Object.keys(SITUATION_LABEL).sort()).toEqual(['Inactive', 'Incompatible', 'Mapped', 'Matched', 'NotFound'])
    expect(SITUATION_LABEL.Matched.tone).toBe('ok')
    expect(SITUATION_LABEL.NotFound.tone).toBe('crit')
    expect(SITUATION_LABEL.Inactive.text).toBe('Inativo no Estoque')
  })

  it('o teto do arquivo é o do servidor (2 MB)', () => {
    expect(MAX_FILE_BYTES).toBe(2 * 1024 * 1024)
  })
})
