import { describe, expect, it } from 'vitest'
import { externalBadge, externalPriceNotes as notes, externalPrimary, fulfillmentAction, timelineLabel } from './orders'

// O Intl separa "R$" do valor com espaço não separável.
const externalPriceNotes = (...args: Parameters<typeof notes>) => notes(...args).map((n) => n.replace(/\s/g, ' '))

describe('pedido pago fora (MKT-00i1)', () => {
  it('preço praticado com a diferença para a tabela e para o mínimo', () => {
    expect(externalPriceNotes(95.9, 100, null)).toEqual(['R$ 4,10 abaixo da tabela'])
    expect(externalPriceNotes(110, 100, 50)).toEqual(['R$ 10,00 acima da tabela'])
    expect(externalPriceNotes(100, 100, null)).toEqual(['Igual à tabela'])
    expect(externalPriceNotes(30, 100, 50)).toEqual(['R$ 70,00 abaixo da tabela', 'R$ 20,00 abaixo do mínimo'])
    expect(externalPriceNotes(30, null, null)).toEqual([])
  })

  it('selo com a fonte e o número de fora', () => {
    expect(externalBadge('canal-teste', '2000123')).toBe('canal-teste · nº 2000123')
    expect(externalBadge('canal-teste', null)).toBe('canal-teste')
  })

  it('sem cobrança nem pagamento no ERP: aberto espera; pago, segue a entrega', () => {
    expect(externalPrimary('Open', fulfillmentAction('Open'))).toBeNull()
    expect(externalPrimary('AwaitingPayment', fulfillmentAction('AwaitingPayment'))).toBeNull()
    expect(externalPrimary('Paid', fulfillmentAction('Paid'))).toEqual({ verb: 'Separar', dialog: 'pick' })
    expect(externalPrimary('Invoiced', fulfillmentAction('Invoiced'))?.verb).toBe('Informar envio')
    expect(timelineLabel('import')).toMatch(/^Pedido recebido de fora/)
  })
})
