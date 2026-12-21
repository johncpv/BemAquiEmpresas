import { describe, expect, it } from 'vitest'
import { countLines, endRequest } from './EndShiftForm'

const detail = { version: 7, countMethods: [{ id: 'cash', name: 'Dinheiro', type: 'Cash' }, { id: 'pix', name: 'Pix', type: 'Pix' }] }

describe('"Encerrar turno" na retaguarda (PDV-18)', () => {
  it('exige o motivo; sem contagem manda só o motivo e a versão', () => {
    expect(endRequest(detail, { reason: ' ', withoutCount: true, counted: {}, kept: null })).toEqual({ ok: false, message: 'Informe o motivo.' })
    expect(endRequest(detail, { reason: ' Operador foi embora ', withoutCount: true, counted: { cash: '10.00' }, kept: '5.00' }))
      .toEqual({ ok: true, body: { reason: 'Operador foi embora', version: 7, withoutCount: true } })
  })

  it('com contagem manda uma linha por forma e o fundo que fica, que não passa do dinheiro contado', () => {
    const form = { reason: 'Aparelho trocado', withoutCount: false, counted: { cash: '312.00' }, kept: '100.00' }
    expect(endRequest(detail, form)).toEqual({
      ok: true,
      body: { reason: 'Aparelho trocado', version: 7, withoutCount: false, keptAmount: 100, lines: [{ paymentMethodId: 'cash', counted: 312 }, { paymentMethodId: 'pix', counted: 0 }] },
    })
    expect(endRequest(detail, { ...form, kept: '400.00' })).toEqual({ ok: false, message: 'O fundo que fica não pode passar do dinheiro contado.' })
  })

  it('loja sem forma Dinheiro cadastrada conta o dinheiro numa linha sem forma', () => {
    expect(countLines({ countMethods: [{ id: 'pix', name: 'Pix', type: 'Pix' }] })[0]).toEqual({ key: 'dinheiro', id: null, name: 'Dinheiro', cash: true })
  })
})
