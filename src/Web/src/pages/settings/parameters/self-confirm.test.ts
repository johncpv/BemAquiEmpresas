import { describe, expect, it } from 'vitest'
import { canConfirm } from '../../finance/reconciliation/reconciliation'
import { SELF_CONFIRM_OPTIONS, selfConfirmChanged } from './self-confirm'

describe('autoconfirmação da conciliação (FIN-10b)', () => {
  it('tem as três opções na ordem da tela, começando por Nunca', () => {
    expect(SELF_CONFIRM_OPTIONS.map((o) => o.label)).toEqual(['Nunca', 'Só o Proprietário', 'Qualquer aprovador'])
  })

  it('pede o código quando o modo ou o valor máximo mudam', () => {
    expect(selfConfirmChanged('Never', 'Never', 1000, 1000)).toBe(false)
    expect(selfConfirmChanged('Never', 'Never', 1000, 1000.001)).toBe(false)
    expect(selfConfirmChanged('Never', 'OwnerOnly', 1000, 1000)).toBe(true)
    expect(selfConfirmChanged('OwnerOnly', 'OwnerOnly', 1000, 1500)).toBe(true)
    expect(selfConfirmChanged('OwnerOnly', 'OwnerOnly', 1000, 1000, 5000, 5000)).toBe(false)
    expect(selfConfirmChanged('OwnerOnly', 'OwnerOnly', 1000, 1000, 5000, 8000)).toBe(true)
  })

  it('o par da minha linha só fica ativo quando o servidor libera', () => {
    expect(canConfirm({ line: { blocked: false } })).toBe(true)
    expect(canConfirm({ line: { blocked: true } })).toBe(false)
    expect(canConfirm({ line: { blocked: true }, selfConfirm: true })).toBe(true)
  })
})
