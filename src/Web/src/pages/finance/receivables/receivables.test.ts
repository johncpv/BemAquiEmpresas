import { describe, expect, it } from 'vitest'
import { channelLabel, isFromPartnerApp, ORIGIN_OPTIONS, originFilter, originTag, receivablePrefill, situation } from './receivables'

describe('situação do título a receber (FIN-01 CA 6 e 7)', () => {
  const base = { status: 'Open' as const, isOverdue: false, isDueToday: false }
  it('vencido e vence hoje vêm do servidor e têm prioridade', () => {
    expect(situation({ ...base, isOverdue: true })).toEqual({ label: 'Vencido', tone: 'crit' })
    expect(situation({ ...base, status: 'PartiallyPaid', isOverdue: true }).label).toBe('Vencido')
    expect(situation({ ...base, isDueToday: true })).toEqual({ label: 'Vence hoje', tone: 'warn' })
  })
  it('as demais situações gravadas', () => {
    expect(situation(base)).toEqual({ label: 'Em aberto', tone: 'info' })
    expect(situation({ ...base, status: 'PartiallyPaid' }).label).toBe('Parcial')
    expect(situation({ ...base, status: 'Paid' })).toEqual({ label: 'Pago', tone: 'ok' })
    expect(situation({ ...base, status: 'Cancelled' }).tone).toBe('neutral')
    expect(situation({ ...base, status: 'Planned' }).label).toBe('Previsto')
  })
})

describe('título pré-preenchido pela venda do bem (PAT-02 CA 7)', () => {
  it('lê cliente, valor, emissão e descrição da URL', () => {
    expect(receivablePrefill({ cliente: 'p1', clienteNome: 'Metal Sul', valor: '48500.75', emissao: '2026-11-01', descricao: 'Venda do bem PAT-00007 — Torno' })).toEqual({
      customer: { id: 'p1', label: 'Metal Sul', termId: null }, description: 'Venda do bem PAT-00007 — Torno', amount: '48500.75', issueDate: '2026-11-01',
    })
  })

  it('sem comprador, valor inválido ou data fora do padrão, o campo fica vazio', () => {
    expect(receivablePrefill({ valor: 'abc', emissao: '01/11/2026' })).toEqual({ customer: null, description: '', amount: null, issueDate: null })
  })
})

describe('recebível de venda em Contas a receber (VND-01)', () => {
  it('canal da venda em português; traço no título que não vem de venda', () => {
    expect(channelLabel('Online')).toBe('Loja virtual')
    expect(channelLabel('ServiceOrder')).toBe('OS')
    expect(channelLabel('Pos')).toBe('Balcão')
    expect(channelLabel(null)).toBe('—')
    expect(channelLabel('Novo')).toBe('Novo')
  })

  it('o filtro "Origem" tem só Vendas', () => {
    expect(ORIGIN_OPTIONS).toEqual([{ value: 'vendas', label: 'Vendas' }, { value: 'cartoes', label: 'Cartões' }])
    expect(originFilter(true, 'cartoes')).toBe('cartoes')
    expect(originFilter(false, 'cartoes')).toBeUndefined()
    expect(originFilter(true, 'outra')).toBeUndefined()
  })
})

describe('título enviado por aplicativo (INT-08a CA 5)', () => {
  it('mostra a etiqueta Aplicativo e trava o que muda só pelo aplicativo', () => {
    expect(originTag('PartnerApp')).toBe('Aplicativo')
    expect(originTag('Contract')).toBe('Contrato')
    expect(originTag('Opening')).toBe('Implantação')
    expect(originTag('Manual')).toBeNull()
    expect(isFromPartnerApp({ origin: 'PartnerApp' })).toBe(true)
    expect(isFromPartnerApp({ origin: 'Manual' })).toBe(false)
  })
})
