import { useId, useState } from 'react'
import { createLaunchFromLine, useListAccounts, useListCostCenters, useListFinanceCustomers, useListFinanceSuppliers } from '@/api/generated/bemaqui'
import type { ReconUnpairedLine } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { formatDate } from '@/lib/format'
import { launchKeyword, LAUNCH_NEW_PARTY, RULE_KEYWORD_MIN } from './reconciliation'

const primary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50'
const secondary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-50'
const NEW = '__novo__'

/**
 * BNK-05a: "Lançar despesa" (linha de saída) ou "Lançar receita" (linha de entrada) a partir do extrato. Valor e data são os da linha (fixos). O fornecedor
 * (ou cliente) vem sugerido pelo CNPJ ou nome do Pix, é opcional e, se não existe, nasce só com o nome; a categoria é obrigatória e vem da regra "Lembrar"
 * quando há. Um clique cria o título já pago (ou recebido), a transação e a conciliação. `needsDateReason`: o motivo da data só aparece quando o servidor o exige.
 */
export function LaunchDialog({ accountId, item, cap, canApprove, canCreateParty, canRemember, needsDateReason, masked = false, primaryAction, onDone }: {
  accountId: string; item: ReconUnpairedLine; cap: number; canApprove: boolean; canCreateParty: boolean; canRemember: boolean; needsDateReason: boolean; masked?: boolean; primaryAction: boolean; onDone: () => Promise<void>
}) {
  const line = item.line
  const expense = line.amount < 0
  const value = Math.abs(line.amount)
  const partyId = useId()
  const chart = useListAccounts()
  const centers = useListCostCenters()
  // Revisão de segurança M5: quem vê a contraparte mascarada não usa o nome nem o documento do extrato (mascarados) para sugerir nem cadastrar.
  const counterpartyName = masked ? null : line.counterpartyName
  const counterpartyDocument = masked ? null : line.counterpartyDocument
  const hint = counterpartyDocument ?? counterpartyName ?? ''
  const suppliers = useListFinanceSuppliers({ q: hint || undefined })
  const customers = useListFinanceCustomers({ q: hint || undefined })
  const matches = ((expense ? suppliers.data : customers.data) ?? []) as { id: string; name: string; document: string | null }[]
  const options = (chart.data ?? []).filter((a) => a.acceptsEntries && a.isActive && (expense ? a.type !== 'Revenue' : a.type === 'Revenue'))

  const [party, setParty] = useState('')
  const [partyName, setPartyName] = useState('')
  const [account, setAccount] = useState('')
  const [center, setCenter] = useState('')
  const [note, setNote] = useState('')
  const [remember, setRemember] = useState(false)
  const [backdate, setBackdate] = useState('')

  const exact = matches.find((m) => counterpartyDocument && m.document?.replace(/\D/g, '') === counterpartyDocument.replace(/\D/g, ''))
  const chosenParty = party || exact?.id || NEW
  const creating = chosenParty === NEW
  const typedName = partyName || counterpartyName || ''
  const chosenAccount = account || item.launchAccountId || ''
  const accountView = options.find((a) => a.id === chosenAccount)
  const outsideDre = accountView?.dreGroup === 'OutsideDre'
  const overCap = line.source === 'Ofx' && value > cap
  const keyword = launchKeyword(creating ? typedName : matches.find((m) => m.id === chosenParty)?.name ?? '', counterpartyName, line.description)
  const noun = expense ? 'fornecedor' : 'cliente'
  const verb = expense ? 'Lançar despesa' : 'Lançar receita'

  const submit = async (confirmDuplicate: boolean) => {
    await createLaunchFromLine(accountId, line.id, {
      partyId: creating ? null : chosenParty, partyName: creating ? typedName.trim() || null : null, accountId: chosenAccount, costCenterId: center || null, note: note.trim() || null,
      rememberRule: remember, ruleKeyword: remember ? keyword : null, backdateReason: backdate.trim() || null, lineVersion: line.version, confirmDuplicate,
    })
    await onDone()
  }

  return (
    <ConfirmDialog size="lg" verb={verb} done={expense ? 'Despesa lançada' : 'Receita lançada'} title={verb}
      description={expense
        ? 'O dinheiro já saiu do banco: o sistema cria o título já pago na data do extrato, a transação de saída e a conciliação, sem ordem de pagamento.'
        : 'O dinheiro já entrou no banco: o sistema cria o título já recebido na data do extrato, a transação de entrada e a conciliação.'}
      onOpen={() => { setParty(''); setPartyName(''); setAccount(''); setCenter(''); setNote(''); setRemember(false); setBackdate('') }}
      preconditions={[
        { ok: !line.blocked, text: line.blockedReason ?? 'Quem importou um arquivo OFX não confirma a conciliação dele.' },
        { ok: !overCap || canApprove, text: `Linha de OFX acima de ${cap.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}: só quem aprova em Caixa e pagamentos confirma.` },
        { ok: !!chosenAccount, text: 'Categoria escolhida.' },
        { ok: !creating || canCreateParty, text: `Cadastrar ${noun} novo exige poder criar terceiros: escolha um da lista.` },
        { ok: !creating || typedName.trim().length > 0, text: `Escolha o ${noun} da lista ou digite o nome (a contraparte do extrato está mascarada para o seu perfil).` },
        { ok: !remember || keyword.length >= RULE_KEYWORD_MIN, text: `Para lembrar, a palavra precisa ter ${RULE_KEYWORD_MIN} ou mais caracteres: digite o nome do ${noun}.` },
        { ok: !needsDateReason || backdate.trim().length > 0, text: 'Motivo da data (data antiga ou período fechado).' },
      ]}
      impact={(
        <dl className="grid grid-cols-2 gap-1 text-sm">
          <dt>{expense ? 'Sai da conta' : 'Entra na conta'} ({formatDate(line.date)})</dt><dd className="text-right"><Money value={line.amount} /></dd>
          <dt>Categoria</dt><dd className="text-right">{accountView ? `${accountView.code} ${accountView.name}` : '—'}</dd>
          <dt className="font-semibold">Efeito na DRE</dt><dd className="text-right font-semibold">{outsideDre ? 'nenhum (fora da DRE)' : expense ? 'despesa na categoria' : 'receita na categoria'}</dd>
        </dl>
      )}
      recovery={{ verb: 'Lançar mesmo assim', done: expense ? 'Despesa lançada' : 'Receita lançada', when: (code) => code === 'possible_duplicate', onSelect: () => submit(true) }}
      onConfirm={() => submit(false)}
      trigger={<button type="button" disabled={line.blocked} title={line.blocked ? line.blockedReason ?? undefined : undefined} className={primaryAction ? primary : secondary}>{verb}</button>}>
      <p className="mt-3 text-xs text-muted-foreground">{expense ? 'Gasto pessoal dos sócios não é despesa da empresa: escolha "Retirada de sócios", que fica fora da DRE.' : 'Receita lançada daqui não passa por pedido ou contrato: use para o que já entrou no banco sem registro.'}</p>
      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <div className="space-y-1 text-sm font-medium sm:col-span-2">
          <label htmlFor={partyId}>{expense ? 'Fornecedor' : 'Cliente'} (opcional)</label>
          <select id={partyId} value={chosenParty} onChange={(e) => setParty(e.target.value)} className={inputClass}>
            <option value={NEW}>{LAUNCH_NEW_PARTY}</option>
            {matches.map((m) => <option key={m.id} value={m.id}>{m.name}{m.document ? ` · ${m.document}` : ''}</option>)}
          </select>
        </div>
        {creating ? (
          <label className="space-y-1 text-sm font-medium sm:col-span-2">Nome do {noun} novo<input value={partyName || counterpartyName || ''} maxLength={100} onChange={(e) => setPartyName(e.target.value)} className={inputClass} /></label>
        ) : null}
        <label className="space-y-1 text-sm font-medium sm:col-span-2">Categoria
          <select value={chosenAccount} onChange={(e) => setAccount(e.target.value)} className={inputClass}>
            <option value="">Escolha</option>{options.map((a) => <option key={a.id} value={a.id}>{a.code} {a.name}</option>)}
          </select>
        </label>
        <label className="space-y-1 text-sm font-medium">Centro de custo (opcional)
          <select value={center} onChange={(e) => setCenter(e.target.value)} className={inputClass}><option value="">Sem centro de custo</option>{(centers.data ?? []).filter((c) => c.isActive).map((c) => <option key={c.id} value={c.id}>{c.code} {c.name}</option>)}</select>
        </label>
        <label className="space-y-1 text-sm font-medium">Observação (opcional)<input value={note} maxLength={200} onChange={(e) => setNote(e.target.value)} className={inputClass} /></label>
        {canRemember ? (
          <label className="flex min-h-11 items-center gap-3 text-sm sm:col-span-2">
            <input type="checkbox" className="size-5 accent-primary" checked={remember} onChange={(e) => setRemember(e.target.checked)} />
            Lembrar: {keyword || 'esta descrição'} → esta categoria
          </label>
        ) : null}
        {needsDateReason ? <label className="space-y-1 text-sm font-medium sm:col-span-2">Motivo da data (data antiga ou período fechado)<input value={backdate} maxLength={200} onChange={(e) => setBackdate(e.target.value)} className={inputClass} /></label> : null}
      </div>
    </ConfirmDialog>
  )
}
