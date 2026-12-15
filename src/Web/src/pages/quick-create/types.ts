import type { AccountType, BankAccountKind, PartyRoleKind, PaymentMethodType } from '@/api/generated/model'

/** O registro criado, no formato de opção do campo de origem (UX-02 CA 3). `raw` é a resposta da API, para o que a escolha puxa. */
export interface QuickOption {
  id: string
  label: string
  hint?: string
  raw: unknown
}

/** Sugestões da tela de origem para o formulário (além do termo buscado). */
export interface QuickParams {
  role?: PartyRoleKind
  paymentMethodType?: PaymentMethodType
  /** Conta do plano de contas: o tipo que o campo aceita (receita no título a receber, despesa no a pagar). */
  accountType?: AccountType
  /** Conta bancária: caixa quando a forma de pagamento é Dinheiro. */
  bankKind?: BankAccountKind
}

/** Corpo de um cadastro rápido: monta o painel com o formulário de cadastro e chama `onCreated` com o registro gravado. */
export interface QuickBodyProps {
  term: string
  params?: QuickParams
  onCreated: (option: QuickOption) => Promise<void>
  onClose: () => void
}
