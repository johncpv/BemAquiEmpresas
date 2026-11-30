import { BankAccountPanel } from '@/pages/finance/BankAccountPanel'
import type { QuickBodyProps } from '../types'

/** Conta bancária no cadastro rápido (UX-02b): o painel de Contas e caixas; caixa quando a tela de origem pede (forma Dinheiro). */
export default function QuickBankAccount({ term, params, onCreated, onClose }: QuickBodyProps) {
  return <BankAccountPanel account={null} defaultName={term} defaultKind={params?.bankKind} onClose={onClose} onSaved={onClose}
    onCreated={(a) => void onCreated({ id: a.id, label: a.name, raw: a })} />
}
