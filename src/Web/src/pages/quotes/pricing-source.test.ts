import { describe, expect, it } from 'vitest'
import { contributionMargin, costOriginLabel, costSourceLabel, priceSourceLabel, refreshLineLabel, roundPrice, suggested } from './quotes'

describe('PRC-03: origem do preço e sugerido com despesas', () => {
  it('chip pela origem; sem origem, só o "Digitado à mão" de antes', () => {
    expect(priceSourceLabel('PriceList', true)).toBe('Da tabela')
    expect(priceSourceLabel('Suggested', false)).toBe('Sugerido')
    expect(priceSourceLabel('Manual', true)).toBe('Digitado à mão')
    expect(priceSourceLabel(null, true)).toBe('Digitado à mão')
    expect(priceSourceLabel(undefined, false)).toBeNull()
    // CAT-03a CA 1 e 8: na padrão (sem nome) o chip é o de hoje; fora dela, o nome da tabela.
    expect(priceSourceLabel('PriceList', true, null)).toBe('Da tabela')
    expect(priceSourceLabel('PriceList', true, 'Construtora X')).toBe('Da tabela Construtora X')
    expect(priceSourceLabel('Suggested', false, 'Construtora X')).toBe('Sugerido')
  })

  it('sugerido como o servidor: despesas por dentro e arredondamento; sem despesas, o de antes', () => {
    expect(suggested(100, 'Margin', 40, 10)).toBe(200)
    expect(suggested(1000, 'Markup', 40)).toBe(1400)
    expect(suggested(1000, 'Margin', 40)).toBe(1666.67)
    expect(suggested(100, 'Margin', 40, 10, 'End90')).toBe(200.9)
    expect(suggested(100, 'Margin', 95, 10)).toBeNull()
    expect(roundPrice(10.01, 'Up050')).toBe(10.5)
    expect(roundPrice(10.95, 'End99')).toBe(10.99)
  })

  it('rótulos de origem, prévia e margem de contribuição', () => {
    expect(costOriginLabel('CostSheet', 3)).toBe('Ficha do item, versão 3')
    expect(costOriginLabel('OwnItem', null)).toBe('Custo do próprio item')
    expect(costOriginLabel(null, null)).toBeNull()
    expect(costSourceLabel('AverageCost')).toBe('custo médio')
    expect(costSourceLabel(null)).toBeNull()
    expect(refreshLineLabel({ itemDescription: 'Elevador', costType: 'Material', itemName: 'Cabo', hours: 2 })).toBe('Elevador · Cabo · 2 un.')
    expect(refreshLineLabel({ itemDescription: 'Elevador', positionName: 'Montador', hours: 3 })).toBe('Elevador · Montador · 3 h')
    expect(contributionMargin(200, 100, 20)).toBe(40)
  })
})
