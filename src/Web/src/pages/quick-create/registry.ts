import { type ComponentType, lazy } from 'react'
import type { QuickBodyProps, QuickParams } from './types'

export interface QuickKind {
  /** Ação de criar do módulo do cadastro (camadas 1 a 3 pelo `useCan`; o servidor confere de novo no POST). */
  perm: string
  /** "+ Novo fornecedor" ao lado do rótulo. */
  button: string
  /** "Cadastrar fornecedor" no fim da busca do Combobox (o Combobox completa com o termo). */
  create: string
  params?: QuickParams
  /** Listas a atualizar antes de selecionar (prefixo da chave do TanStack Query; as buscas dos Combobox das telas ligadas também). */
  invalidate: string[]
  body: ComponentType<QuickBodyProps>
}

const PARTY_LISTS = ['/api/v1/parties', 'finance-suppliers', 'finance-customers', 'purchase-suppliers', 'quote-customers']
const QuickParty = lazy(() => import('./bodies/QuickParty'))

/**
 * Registro do cadastro rápido (UX-02a). Cadastro novo entra aqui: permissão de criar, rótulos, listas e o corpo (lazy, para não pesar no
 * pacote da tela que usa e para não criar import circular com os formulários que também usam o cadastro rápido). Ver a story UX-02.
 */
export const QUICK_KINDS = {
  customer: { perm: 'parties.create', button: 'Novo cliente', create: 'Cadastrar cliente', params: { role: 'Customer' }, invalidate: PARTY_LISTS, body: QuickParty },
  supplier: { perm: 'parties.create', button: 'Novo fornecedor', create: 'Cadastrar fornecedor', params: { role: 'Supplier' }, invalidate: PARTY_LISTS, body: QuickParty },
  item: {
    perm: 'inventory.create', button: 'Novo item', create: 'Cadastrar item',
    invalidate: ['/api/v1/inventory/items', 'purchase-items', 'quote-item-search', 'quote-items'],
    body: lazy(() => import('./bodies/QuickItem')),
  },
  category: { perm: 'inventory.create', button: 'Nova categoria', create: 'Cadastrar categoria', invalidate: ['/api/v1/inventory/categories'], body: lazy(() => import('./bodies/QuickCategory')) },
  paymentTerm: {
    perm: 'finance.create', button: 'Nova condição', create: 'Cadastrar condição',
    invalidate: ['/api/v1/finance/payment-terms', '/api/v1/purchasing/payment-terms'],
    body: lazy(() => import('./bodies/QuickPaymentTerm')),
  },
  paymentMethod: {
    perm: 'finance.create', button: 'Nova forma', create: 'Cadastrar forma',
    invalidate: ['/api/v1/finance/payment-methods'],
    body: lazy(() => import('./bodies/QuickPaymentMethod')),
  },
} satisfies Record<string, QuickKind>

export type QuickKindName = keyof typeof QUICK_KINDS
