import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useId, useState } from 'react'
import { createRedemptionFromLine, getGetBankBalancesQueryKey, getListBankAccountsQueryKey, useGetBankBalances, useListAccounts, useListBankAccounts } from '@/api/generated/bemaqui'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { formatDate } from '@/lib/format'
import { toNumber } from '../receivables/receivables'
import { balanceAfterText, brl, investmentAccountName, principalFor, REDEMPTION_DICA, REDEMPTION_WARNING, redemptionMismatch } from './reconciliation'

const primary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50'
const secondary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-50'
const NEW = '__nova__'

/**
 * BNK-05b: "Resgate de aplicação" a partir da linha de entrada. O valor aplicado volta como transferência da conta de aplicação para esta conta
 * (fora da DRE) e só o rendimento entra como lançamento sem OP. Vem preenchido com o mais provável: tudo como valor aplicado, a primeira conta de
 * aplicação e a conta de receita mais usada; a pessoa informa o rendimento e o valor aplicado acompanha. Sem conta de aplicação, oferece criá-la
 * com o que estava aplicado antes do resgate (padrão: o valor aplicado, e ela fica em zero). `onlyYield`: a linha é só do tipo Rendimento, sem
 * palavra de resgate (revisão B5): o diálogo é a segunda opção e não vem com a linha inteira como valor aplicado.
 */
export function RedemptionDialog({ accountId, accountName, item, cap, canApprove, canCreate, onlyYield = false, needsDateReason = true, onDone }: {
  accountId: string; accountName: string; item: ReconUnpairedLine; cap: number; canApprove: boolean; canCreate: boolean; onlyYield?: boolean; needsDateReason?: boolean; onDone: () => Promise<void>
}) {
  const line = item.line
  const fromId = useId()
  const queryClient = useQueryClient()
  const banks = useListBankAccounts({ pageSize: 100 })
  const chart = useListAccounts()
  const balances = useGetBankBalances()
  const investments = (banks.data?.items ?? []).filter((a) => a.isActive && a.kind === 'Investment' && a.id !== accountId)
  const revenue = (chart.data ?? []).filter((a) => a.acceptsEntries && a.isActive && a.type === 'Revenue')
  const suggestedYieldAccount = (item.action?.entryKind === 'Yield' ? item.action.accountId : null) ?? revenue.find((a) => a.code === '1.3')?.id ?? ''

  const [from, setFrom] = useState('')
  const [newName, setNewName] = useState('')
  const [confirmCreate, setConfirmCreate] = useState(false)
  const initialPrincipal = onlyYield ? null : String(line.amount)
  const initialYield = onlyYield ? String(line.amount) : null
  const [principal, setPrincipal] = useState<string | null>(initialPrincipal)
  const [yieldValue, setYieldValue] = useState<string | null>(initialYield)
  const [opening, setOpening] = useState<string | null>(null)
  const [yieldAccount, setYieldAccount] = useState('')
  const [backdate, setBackdate] = useState('')

  const chosenFrom = from || investments[0]?.id || (canCreate ? NEW : '')
  const creating = chosenFrom === NEW
  const p = toNumber(principal)
  const y = toNumber(yieldValue)
  const mismatch = redemptionMismatch(line.amount, p, y)
  const planAccount = yieldAccount || suggestedYieldAccount
  const overCap = line.source === 'Ofx' && line.amount > cap
  // M1: a conta nova nasce com o que estava aplicado antes; sem mexer, acompanha o valor aplicado e fica em zero depois do resgate.
  const openingValue = opening ?? principal
  const o = toNumber(openingValue)
  const fromBalance = creating ? undefined : balances.data?.accounts?.find((b) => b.id === chosenFrom)?.currentBalance
  const goesNegative = fromBalance !== undefined && fromBalance - p < 0

  return (
    <ConfirmDialog size="lg" verb="Conciliar o resgate" done="Resgate conciliado" title="Resgate de aplicação"
      description="O valor aplicado volta como transferência da conta de aplicação para esta conta, fora da DRE. Só o rendimento entra como receita."
      onOpen={() => {
        setFrom(''); setNewName(investmentAccountName(accountName)); setConfirmCreate(false); setPrincipal(initialPrincipal); setYieldValue(initialYield); setOpening(null); setYieldAccount(''); setBackdate('')
      }}
      preconditions={[
        { ok: !line.blocked, text: line.blockedReason ?? 'Quem importou um arquivo OFX não confirma a conciliação dele.' },
        { ok: !overCap || canApprove, text: `Linha de OFX acima de ${cap.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}: só quem aprova em Caixa e pagamentos confirma.` },
        { ok: !!chosenFrom, text: 'Conta de aplicação escolhida. Peça a quem cadastra contas para criar uma do tipo Aplicação financeira.' },
        ...(creating ? [{ ok: newName.trim().length > 0 && confirmCreate, text: 'Confirme a criação da conta de aplicação.' }, { ok: o >= 0, text: 'Informe quanto estava aplicado antes do resgate (zero ou mais).' }] : []),
        { ok: !mismatch, text: mismatch ?? 'Valor aplicado mais rendimento igual à linha.' },
        ...(y > 0 ? [{ ok: !!planAccount, text: 'Conta de receita do rendimento escolhida.' }] : []),
      ]}
      impact={(
        <dl className="grid grid-cols-2 gap-1 text-sm">
          <dt>Transferência {creating ? `de ${newName.trim() || 'conta nova'}` : `de ${investments.find((a) => a.id === chosenFrom)?.name ?? ''}`}</dt><dd className="text-right"><Money value={p} /></dd>
          <dt>Rendimento (receita na DRE)</dt><dd className="text-right"><Money value={y} /></dd>
          <dt className="font-semibold">Entra na conta ({formatDate(line.date)})</dt><dd className="text-right font-semibold"><Money value={line.amount} /></dd>
        </dl>
      )}
      onConfirm={async () => {
        await createRedemptionFromLine(accountId, line.id, {
          fromAccountId: creating ? null : chosenFrom, newAccountName: creating ? newName.trim() : null, principal: p, yield: y,
          yieldAccountId: y > 0 ? planAccount || null : null, reason: null, backdateReason: backdate.trim() || null, lineVersion: line.version,
          openingBalance: creating ? o : null,
        })
        if (creating) await queryClient.invalidateQueries({ queryKey: getListBankAccountsQueryKey() })
        await queryClient.invalidateQueries({ queryKey: getGetBankBalancesQueryKey() })
        await onDone()
      }}
      trigger={<button type="button" disabled={line.blocked} title={line.blocked ? line.blockedReason ?? undefined : undefined} className={onlyYield ? secondary : primary}>Resgate de aplicação</button>}>
      {/* O exemplo fica escrito (não numa Dica): o diálogo põe o foco no primeiro botão, e a Dica abriria sozinha. */}
      <p className="mt-3 text-sm text-warn-ink">{REDEMPTION_WARNING}</p>
      <p className="text-xs text-muted-foreground">Exemplo: {REDEMPTION_DICA}</p>
      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <div className="space-y-1 text-sm font-medium sm:col-span-2">
          <label htmlFor={fromId}>Conta de aplicação (de onde o dinheiro voltou)</label>
          <select id={fromId} value={chosenFrom} onChange={(e) => setFrom(e.target.value)} className={inputClass}>
            {investments.length === 0 && !canCreate ? <option value="">Nenhuma conta de aplicação</option> : null}
            {investments.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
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
            <label className="block space-y-1 text-sm font-medium">Quanto estava aplicado antes deste resgate?<MoneyInput value={openingValue} onChange={setOpening} /></label>
            <p className="text-xs text-muted-foreground">Vira o saldo inicial da conta em {formatDate(line.date)}. Com o valor aplicado que voltou ({brl(p)}), {balanceAfterText(o - p, 'deste resgate')}.</p>
          </div>
        ) : null}
        {goesNegative ? (
          <p role="status" className="rounded border border-warn-soft bg-warn-soft px-2 py-1 text-xs text-warn-ink sm:col-span-2">
            O saldo de {investments.find((a) => a.id === chosenFrom)?.name} fica negativo (<Money value={(fromBalance ?? 0) - p} />): o que estava aplicado não foi registrado.{' '}
            <Link to={'/app/financeiro/contas//extrato' as never} params={{ id: chosenFrom } as never} className="font-semibold text-primary underline">Ajustar saldo</Link>
          </p>
        ) : null}
        <label className="space-y-1 text-sm font-medium">Rendimento<MoneyInput value={yieldValue} onChange={(v) => { setYieldValue(v); setPrincipal(String(principalFor(line.amount, toNumber(v)))) }} /></label>
        <label className="space-y-1 text-sm font-medium">Valor aplicado que voltou<MoneyInput value={principal} onChange={setPrincipal} /></label>
        {y > 0 ? (
          <label className="space-y-1 text-sm font-medium sm:col-span-2">Conta de receita do rendimento
            <select value={planAccount} onChange={(e) => setYieldAccount(e.target.value)} className={inputClass}><option value="">Escolha</option>{revenue.map((a) => <option key={a.id} value={a.id}>{a.code} {a.name}</option>)}</select>
          </label>
        ) : null}
        {needsDateReason ? <label className="space-y-1 text-sm font-medium sm:col-span-2">Motivo da data (data antiga ou período fechado)<input value={backdate} maxLength={200} onChange={(e) => setBackdate(e.target.value)} className={inputClass} /></label> : null}
      </div>
    </ConfirmDialog>
  )
}
