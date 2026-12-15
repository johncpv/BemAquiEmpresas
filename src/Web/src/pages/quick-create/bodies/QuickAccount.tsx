import { useListAccounts } from '@/api/generated/bemaqui'
import { AccountPanel } from '@/pages/finance/AccountPanel'
import type { QuickBodyProps } from '../types'
import { QuickPending } from './QuickPending'

/** Conta do plano de contas no cadastro rápido (UX-02b): o painel do Plano de contas, com a lista para a conta pai e o tipo do campo. */
export default function QuickAccount({ term, params, onCreated, onClose }: QuickBodyProps) {
  const all = useListAccounts()
  if (all.isPending || all.isError) return <QuickPending title="Nova conta contábil" what="da conta" failed={all.isError} onRetry={() => void all.refetch()} onClose={onClose} />
  return <AccountPanel account={null} parent={null} all={all.data} defaultName={term} defaultType={params?.accountType} onClose={onClose} onSaved={onClose}
    onCreated={(a) => void onCreated({ id: a.id, label: `${a.code} ${a.name}`, raw: a })} />
}
