import * as Dialog from '@radix-ui/react-dialog'
import { useState } from 'react'
import { createBankAccount, updateBankAccount } from '@/api/generated/bemaqui'
import type { BankAccountDetail, BankAccountInput, BankAccountKind } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { saveOnEnter } from '@/components/form/save-on-enter'
import { ImportedTag } from '@/components/ui/imported-tag'
import { SidePanel } from '@/components/ui/side-panel'
import { notifySuccess } from '@/components/ui/messages'
import { BankAccountActions } from './BankAccountActions'
import { type Draft, toDraft } from './bank-account-draft'
import { BankAccountFields } from './BankAccountFields'

/**
 * Painel da conta (CAD-05b CA 1 a 9). Quem só vê recebe os dados mascarados do servidor e o painel fica só leitura; a troca
 * de banco, agência ou conta é conferida no servidor (CA 9) e o motivo da recusa aparece no formulário. O mesmo painel serve ao cadastro
 * rápido (UX-02b): nome e tipo (banco ou caixa) sugeridos pela tela de origem e `onCreated` com a conta criada (sem ele, `onSaved(true)`).
 */
export function BankAccountPanel({ account, focusBalance, onClose, onSaved, onCreated, defaultName = '', defaultKind }: {
  account: BankAccountDetail | null
  focusBalance?: boolean
  onClose: () => void
  onSaved: (created: boolean) => void
  onCreated?: (created: BankAccountDetail) => void
  defaultName?: string
  defaultKind?: BankAccountKind
}) {
  const [initial] = useState<Draft>(() => (account ? toDraft(account) : { ...toDraft(null), name: defaultName.slice(0, 100), kind: defaultKind ?? toDraft(null).kind }))
  const [draft, setDraft] = useState<Draft>(initial)
  const [error, setError] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const readOnly = account?.masked === true
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)

  const save = async () => {
    const bank = draft.kind === 'Bank'
    const input: BankAccountInput = {
      name: draft.name.trim(), kind: draft.kind, bankCode: bank ? draft.bankCode : null,
      agency: bank ? draft.agency.trim() || null : null, account: bank ? draft.account.trim() || null : null,
      openingBalance: draft.balance === null ? null : Number(draft.balance), openingDate: draft.date || null, isDefault: draft.isDefault,
    }
    try {
      const created = account ? (await updateBankAccount(account.id, input), undefined) : await createBankAccount(input)
      notifySuccess('Conta bancária salva')
      if (created && onCreated) onCreated(created)
      else onSaved(!account)
      return true
    } catch (e) {
      setError(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar a conta.', fields: {} })
      return false
    }
  }

  return (
    <SidePanel open onOpenChange={(o) => !o && onClose()} title={account ? `Conta ${account.name}` : 'Nova conta bancária'} dirty={dirty && !readOnly} onSave={save} initialFocus="first-field"
      footer={(
        <>
          {account ? <BankAccountActions account={account} onDone={() => onSaved(false)} /> : null}
          {/* Dialog.Close: o "Voltar" passa pela guarda de alteração, como o Esc (UX-02b CA 6). */}
          <Dialog.Close asChild><button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</button></Dialog.Close>
          {readOnly ? null : <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar conta bancária</button>}
        </>
      )}
    >
      {account?.importSource ? <div className="mb-3"><ImportedTag source={account.importSource} /></div> : null}
      <div onKeyDown={readOnly ? undefined : saveOnEnter(save)}>
      <BankAccountFields draft={draft} onChange={(patch) => setDraft((d) => ({ ...d, ...patch }))} readOnly={readOnly} isDefault={account?.isDefault ?? false} focusBalance={focusBalance} error={error} />
      </div>
    </SidePanel>
  )
}
