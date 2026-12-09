import { describe, expect, it } from 'vitest'
import { DocumentOrigin } from '@/api/generated/model'
import { ORIGIN_LABELS, ORIGIN_LINKS } from './payables/payables'
import { ORIGIN_OPTIONS, originFilter, originTag } from './receivables/receivables'

/**
 * MKT-00l0 CA 10: os mapas de origem do front conferidos com os valores do cliente gerado. Cada tabela abaixo decide, para TODA origem do enum, o rótulo que a
 * tela mostra (ou nenhum). Origem nova no enum sem decisão aqui reprova (no tsc, pelo Record, e no teste); nenhum mapa tem chave fora do enum.
 */
const ORIGINS = Object.values(DocumentOrigin)

/** Etiqueta no cabeçalho do título a receber (ReceivablePage). */
const RECEIVABLE_TAGS: Record<DocumentOrigin, string | null> = {
  Manual: null, Opening: 'Implantação', Contract: 'Contrato', Recurring: null, Installer: null, Purchase: null, Payroll: null, Maintenance: null, GoodsReceipt: null,
  PayrollForecast: null, IncomingInvoice: null, Sale: null, CardSettlement: null, SalesOrder: null, Subscription: null, PartnerApp: 'Aplicativo',
  MarketplaceOrder: 'Pedido do canal',
}

/** Etiqueta do título a pagar (lista e cabeçalho). */
const PAYABLE_LABELS: Record<DocumentOrigin, string | null> = {
  Manual: null, Opening: 'Implantação', Contract: null, Recurring: 'Recorrente', Installer: 'Instalação', Purchase: 'Compra', Payroll: 'Folha', Maintenance: 'Manutenção',
  GoodsReceipt: 'Recebimento de compra', PayrollForecast: 'Folha prevista', IncomingInvoice: 'Nota de entrada', Sale: null, CardSettlement: null, SalesOrder: null, Subscription: null,
  PartnerApp: null, MarketplaceOrder: null,
}

/** Link do documento de origem do título a pagar. */
const PAYABLE_LINKS: Record<DocumentOrigin, string | null> = {
  Manual: null, Opening: null, Contract: null, Recurring: null, Installer: null, Purchase: '/app/compras/pedidos/', Payroll: null, Maintenance: '/app/patrimonio/manutencao/',
  GoodsReceipt: '/app/compras/recebimentos/', PayrollForecast: null, IncomingInvoice: '/app/fiscal/entrada/', Sale: null, CardSettlement: null, SalesOrder: null, Subscription: null,
  PartnerApp: null, MarketplaceOrder: null,
}

describe('mapas de origem contra o cliente gerado (MKT-00l0)', () => {
  it('toda origem do enum tem decisão nas tabelas do teste', () => {
    for (const table of [RECEIVABLE_TAGS, PAYABLE_LABELS, PAYABLE_LINKS]) {
      expect(Object.keys(table).sort()).toEqual([...ORIGINS].sort())
    }
  })

  it('etiqueta do título a receber por origem', () => {
    for (const origin of ORIGINS) {
      expect(originTag(origin), origin).toBe(RECEIVABLE_TAGS[origin])
    }
  })

  it('rótulo e link do título a pagar por origem, sem chave fora do enum', () => {
    expect(Object.keys(ORIGIN_LABELS).every((k) => (ORIGINS as string[]).includes(k))).toBe(true)
    expect(Object.keys(ORIGIN_LINKS).every((k) => (ORIGINS as string[]).includes(k))).toBe(true)
    for (const origin of ORIGINS) {
      expect(ORIGIN_LABELS[origin] ?? null, origin).toBe(PAYABLE_LABELS[origin])
      expect(ORIGIN_LINKS[origin] ?? null, origin).toBe(PAYABLE_LINKS[origin])
    }
  })

  it('o filtro "Origem" continua Vendas e Cartões', () => {
    expect(ORIGIN_OPTIONS).toEqual([{ value: 'vendas', label: 'Vendas' }, { value: 'cartoes', label: 'Cartões' }])
    expect(originFilter(true, 'vendas')).toBe('vendas')
    expect(originFilter(true, 'cartoes')).toBe('cartoes')
    expect(originFilter(true, 'Sale')).toBeUndefined()
    expect(originFilter(false, 'vendas')).toBeUndefined()
  })
})
