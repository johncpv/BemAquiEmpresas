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
 * Registro do cadastro rápido (UX-02a e UX-02b). Cadastro novo entra aqui: permissão de criar, rótulos, listas e o corpo (lazy, para não pesar no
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
  // UX-02b: os cadastros que já tinham painel próprio.
  unit: { perm: 'inventory.create', button: 'Nova unidade', create: 'Cadastrar unidade', invalidate: ['/api/v1/inventory/units'], body: lazy(() => import('./bodies/QuickUnit')) },
  account: {
    perm: 'finance.create', button: 'Nova conta', create: 'Cadastrar conta',
    invalidate: ['/api/v1/finance/chart-of-accounts'],
    body: lazy(() => import('./bodies/QuickAccount')),
  },
  costCenter: {
    perm: 'finance.create', button: 'Novo centro de custo', create: 'Cadastrar centro de custo',
    invalidate: ['/api/v1/finance/cost-centers'],
    body: lazy(() => import('./bodies/QuickCostCenter')),
  },
  bankAccount: {
    perm: 'finance.create', button: 'Nova conta bancária', create: 'Cadastrar conta bancária',
    invalidate: ['/api/v1/finance/bank-accounts', '/api/v1/finance/bank-accounts/balances'],
    body: lazy(() => import('./bodies/QuickBankAccount')),
  },
  position: { perm: 'hr.create', button: 'Novo cargo', create: 'Cadastrar cargo', invalidate: ['/api/v1/hr/positions', '/api/v1/hr/positions/summary'], body: lazy(() => import('./bodies/QuickPosition')) },
  location: { perm: 'inventory.create', button: 'Novo local', create: 'Cadastrar local', invalidate: ['/api/v1/inventory/locations'], body: lazy(() => import('./bodies/QuickLocation')) },
  workCenter: {
    perm: 'production.create', button: 'Novo centro', create: 'Cadastrar centro de trabalho',
    invalidate: ['/api/v1/production/work-centers', '/api/v1/production/work-centers/suggested-shifts', '/api/v1/hr/positions/work-centers', '/api/v1/assets/choices/work-centers'],
    body: lazy(() => import('./bodies/QuickWorkCenter')),
  },
} satisfies Record<string, QuickKind>

export type QuickKindName = keyof typeof QUICK_KINDS
