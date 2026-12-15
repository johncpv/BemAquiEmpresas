import { useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { createApplicationFromLine, getGetBankBalancesQueryKey, getListBankAccountsQueryKey, useListBankAccounts } from '@/api/generated/bemaqui'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { formatDate } from '@/lib/format'
import { toNumber } from '../receivables/receivables'
import { APPLICATION_DICA, APPLICATION_WARNING, applicationMismatch, balanceAfterText, brl, investmentAccountName } from './reconciliation'

const primary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50'
const NEW = '__nova__'

/**
 * BNK-05c: "Aplicação financeira" a partir da linha de SAÍDA, o espelho do resgate. O valor da linha sai desta conta como transferência para a conta
 * de aplicação (fora da DRE, sem despesa). Vem preenchido com o mais provável: a primeira conta de aplicação (ou criar uma, com saldo inicial zero) e
 * o valor da linha. O mesmo diálogo do resgate, sem rendimento: a aplicação não rende no ato.
 */
export function ApplicationDialog({ accountId, accountName, item, cap, canApprove, canCreate, needsDateReason = true, onDone }: {
  accountId: string; accountName: string; item: ReconUnpairedLine; cap: number; canApprove: boolean; canCreate: boolean; needsDateReason?: boolean; onDone: () => Promise<void>
}) {
  const line = item.line
  const value = Math.abs(line.amount)
  const toId = useId()
  const queryClient = useQueryClient()
  const banks = useListBankAccounts({ pageSize: 100 })
  const investments = (banks.data?.items ?? []).filter((a) => a.isActive && a.kind === 'Investment' && a.id !== accountId)

  const [to, setTo] = useState('')
  const [newName, setNewName] = useState('')
  const [confirmCreate, setConfirmCreate] = useState(false)
  const [amount, setAmount] = useState<string | null>(null)
  const [opening, setOpening] = useState<string | null>(null)
  const [backdate, setBackdate] = useState('')

  const chosenTo = to || investments[0]?.id || (canCreate ? NEW : '')
  const creating = chosenTo === NEW
  const amountValue = amount ?? String(value)
  const a = toNumber(amountValue)
  const o = toNumber(opening)
  const mismatch = applicationMismatch(line.amount, a)
  const overCap = line.source === 'Ofx' && value > cap
  const target = creating ? newName.trim() || 'conta nova' : investments.find((x) => x.id === chosenTo)?.name ?? ''

  const submit = async (confirmDuplicate: boolean) => {
    await createApplicationFromLine(accountId, line.id, {
      toAccountId: creating ? null : chosenTo, newAccountName: creating ? newName.trim() : null, amount: a, backdateReason: backdate.trim() || null, lineVersion: line.version,
      openingBalance: creating ? o : null, confirmDuplicate,
    })
    if (creating) await queryClient.invalidateQueries({ queryKey: getListBankAccountsQueryKey() })
    await queryClient.invalidateQueries({ queryKey: getGetBankBalancesQueryKey() })
    await onDone()
  }

  return (
    <ConfirmDialog size="lg" verb="Conciliar a aplicação" done="Aplicação conciliada" title="Aplicação financeira"
      description="O valor sai desta conta como transferência para a conta de aplicação, fora da DRE. Não é despesa nem receita."
      onOpen={() => { setTo(''); setNewName(investmentAccountName(accountName)); setConfirmCreate(false); setAmount(null); setOpening(null); setBackdate('') }}
      preconditions={[
        { ok: !line.blocked, text: line.blockedReason ?? 'Quem importou um arquivo OFX não confirma a conciliação dele.' },
        { ok: !overCap || canApprove, text: `Linha de OFX acima de ${cap.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}: só quem aprova em Caixa e pagamentos confirma.` },
        { ok: !!chosenTo, text: 'Conta de aplicação escolhida. Peça a quem cadastra contas para criar uma do tipo Aplicação financeira.' },
        ...(creating ? [{ ok: newName.trim().length > 0 && confirmCreate, text: 'Confirme a criação da conta de aplicação.' }, { ok: o >= 0, text: 'Informe quanto já estava aplicado (zero ou mais).' }] : []),
        { ok: !mismatch, text: mismatch ?? 'Valor aplicado igual à linha.' },
      ]}
      impact={(
        <dl className="grid grid-cols-2 gap-1 text-sm">
          <dt>Sai desta conta ({formatDate(line.date)})</dt><dd className="text-right"><Money value={-a} /></dd>
          <dt>Entra em {target}</dt><dd className="text-right"><Money value={a} /></dd>
          <dt className="font-semibold">Efeito na DRE</dt><dd className="text-right font-semibold">nenhum</dd>
        </dl>
      )}
      recovery={{ verb: 'Aplicar mesmo assim', done: 'Aplicação conciliada', when: (code) => code === 'possible_duplicate', onSelect: () => submit(true) }}
      onConfirm={() => submit(false)}
      trigger={<button type="button" disabled={line.blocked} title={line.blocked ? line.blockedReason ?? undefined : undefined} className={primary}>Aplicação financeira</button>}>
      {/* O exemplo fica escrito (não numa Dica): o diálogo põe o foco no primeiro botão, e a Dica abriria sozinha. */}
      <p className="mt-3 text-sm text-warn-ink">{APPLICATION_WARNING}</p>
      <p className="text-xs text-muted-foreground">Exemplo: {APPLICATION_DICA}</p>
      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <div className="space-y-1 text-sm font-medium sm:col-span-2">
          <label htmlFor={toId}>Conta de aplicação (para onde o dinheiro foi)</label>
          <select id={toId} value={chosenTo} onChange={(e) => setTo(e.target.value)} className={inputClass}>
            {investments.length === 0 && !canCreate ? <option value="">Nenhuma conta de aplicação</option> : null}
            {investments.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
            {canCreate ? <option value={NEW}>Criar conta de aplicação</option> : null}
          </select>
        </div>
        {creating ? (
          <div className="space-y-2 rounded-md border border-border p-3 sm:col-span-2">
            <label className="block space-y-1 text-sm font-medium">Nome da conta nova<input value={newName} maxLength={100} onChange={(e) => setNewName(e.target.value)} className={inputClass} /></label>
            <label className="flex min-h-11 items-center gap-3 text-sm">
              <input type="checkbox" className="size-5 accent-primary" checked={confirmCreate} onChange={(e) => setConfirmCreate(e.target.checked)} />
              Criar a conta “{newName.trim() || 'sem nome'}” do tipo Aplicação financeira
            </label>
            <label className="block space-y-1 text-sm font-medium">Quanto já estava aplicado antes desta aplicação?<MoneyInput value={opening ?? '0'} onChange={setOpening} /></label>
            <p className="text-xs text-muted-foreground">Vira o saldo inicial da conta em {formatDate(line.date)}. Com o valor aplicado ({brl(a)}), {balanceAfterText(o + a, 'desta aplicação')}.</p>
          </div>
        ) : null}
        <label className="space-y-1 text-sm font-medium">Valor aplicado<MoneyInput value={amountValue} onChange={setAmount} /></label>
        {needsDateReason ? <label className="space-y-1 text-sm font-medium">Motivo da data (data antiga ou período fechado)<input value={backdate} maxLength={200} onChange={(e) => setBackdate(e.target.value)} className={inputClass} /></label> : null}
      </div>
    </ConfirmDialog>
  )
}
