import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  applyPartnerAccountSuggestion,
  confirmPartnerAccountMap,
  deletePartnerAccountKey,
  deletePartnerAccountRule,
  getGetPartnerAccountMapQueryKey,
  savePartnerAccountKey,
  savePartnerAccountRule,
  savePartnerDefaultCostCenter,
  useGetPartnerAccountMap,
  useListAccounts,
  useListBankAccounts,
  useListCostCenters,
} from '@/api/generated/bemaqui'
import type { AccountDetail, BankAccountDetail, CostCenterDetail, PartnerAccountKeyRow, PartnerAccountMapView, PartnerMapRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { EmptyState, ErrorState, InlineError, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { ToConfirmChip } from '@/components/ui/to-confirm-chip'
import { Dica } from '@/help/Dica'
import {
  ACCOUNT_KEY_PATTERN,
  accountAllowed,
  CATEGORY_PATTERN,
  DOUBLE_COUNT_CODE,
  DOUBLE_COUNT_TITLE,
  LINE_TYPE_LABELS,
  MAP_PATHS,
  MAP_READ_ONLY_TEXT,
  rowStatus,
  useMapAccess,
} from './partner-account-map'

const primary = 'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const field = 'min-h-11 w-full rounded-md border border-input bg-background px-2 py-2 text-sm disabled:opacity-60'

const CATEGORY_DICA = 'Categoria é uma palavra livre que o aplicativo manda junto da linha, como marketplace ou agencias. Serve para mandar a mesma linha para outra conta. Sem categoria própria, vale a conta do tipo.'
const ACCOUNT_KEY_DICA = 'Chave de conta é o nome que o aplicativo dá à conta dele, como bank_main ou gateway. Aqui você diz qual conta do ERP ela é. O aplicativo nunca vê o seu banco.'

/**
 * Aba "Mapa de contas" da página do aplicativo (INT-13): tipo e categoria → conta e centro de custo, por caminho; centro de custo padrão; chaves de conta →
 * conta financeira. O servidor decide as situações; a tela só mostra, filtra as contas por caminho (CA 4) e repassa o aviso de dupla contagem (CA 5).
 */
export function PartnerAccountMapTab({ clientId, name }: { clientId: string; name: string }) {
  const { canView, canEdit } = useMapAccess()
  const query = useGetPartnerAccountMap(clientId, { query: { enabled: canView, retry: false } })
  const accounts = useListAccounts({ query: { enabled: canView } })
  const centers = useListCostCenters({ query: { enabled: canView } })
  const banks = useListBankAccounts({ pageSize: 100 }, { query: { enabled: canView } })

  if (!canView) return <EmptyState title="Você não tem acesso ao mapa de contas." description="É preciso poder ver aplicativos parceiros e o Financeiro." />
  if (query.isPending || accounts.isPending || centers.isPending || banks.isPending) {
    return <div className="space-y-3" aria-busy="true">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-20" />)}</div>
  }
  if (query.isError || accounts.isError || centers.isError || banks.isError || !query.data) {
    return <ErrorState title="Não foi possível carregar o mapa de contas." message="Tente de novo em instantes." onRetry={() => { void query.refetch(); void accounts.refetch(); void centers.refetch(); void banks.refetch() }} />
  }

  return (
    <MapBody
      clientId={clientId}
      name={name}
      view={query.data}
      canEdit={canEdit}
      accounts={accounts.data ?? []}
      centers={(centers.data ?? []).filter((c) => c.isActive)}
      banks={(banks.data?.items ?? []).filter((b) => b.isActive)}
    />
  )
}

function useMapMutation(clientId: string) {
  const client = useQueryClient()
  return async (run: () => Promise<PartnerAccountMapView>) => {
    const view = await run()
    client.setQueryData(getGetPartnerAccountMapQueryKey(clientId), view)
    return view
  }
}

function MapBody({ clientId, name, view, canEdit, accounts, centers, banks }: {
  clientId: string
  name: string
  view: PartnerAccountMapView
  canEdit: boolean
  accounts: AccountDetail[]
  centers: CostCenterDetail[]
  banks: BankAccountDetail[]
}) {
  const apply = useMapMutation(clientId)
  const [error, setError] = useState<string>()
  const [suggesting, setSuggesting] = useState(false)
  const run = async (action: () => Promise<PartnerAccountMapView>) => {
    setError(undefined)
    try {
      await apply(action)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    }
  }
  const applySuggestion = async () => {
    setSuggesting(true)
    try {
      await run(() => applyPartnerAccountSuggestion(clientId))
    } finally {
      setSuggesting(false)
    }
  }

  const noRows = view.rows.every((r) => !r.id)
  const needsConfirmation = view.needsConfirmation
  return (
    <div className="max-w-5xl space-y-4">
      <p className="text-sm text-muted-foreground">
        Diga para qual conta e centro de custo vai cada tipo de linha do {name}. A mudança vale para o que chegar depois: o que já entrou não muda.
      </p>
      {!canEdit ? <p role="note" className="rounded-md bg-muted p-2 text-sm text-muted-foreground">{MAP_READ_ONLY_TEXT}</p> : null}
      <InlineError id="mapa-erro" message={error} />

      {view.doubleCounts.length > 0 ? (
        <section role="alert" className="rounded-md border border-border border-l-4 border-l-warn bg-card p-4">
          <h2 className="text-base font-semibold">{DOUBLE_COUNT_TITLE}</h2>
          <p className="mt-1 text-sm text-muted-foreground">
            A categoria {view.doubleCounts.map((d) => d.category ?? 'sem categoria').join(', ')} vai para conta de resultado no Título e no Fechamento. Aponte o Título para uma conta Fora da DRE quando o Fechamento já traz a receita.
          </p>
        </section>
      ) : null}

      {needsConfirmation ? (
        <section className="rounded-md border border-border border-l-4 border-l-warn bg-card p-4">
          <div className="flex flex-wrap items-center gap-2">
            <h2 className="text-base font-semibold">Mapa sugerido pelo plano de contas padrão</h2>
            <ToConfirmChip state="ToConfirm" canEdit={canEdit} onConfirm={() => apply(() => confirmPartnerAccountMap(clientId))} field="mapa de contas" />
          </div>
        </section>
      ) : null}

      {view.hasProposals && noRows ? (
        <EmptyState
          title="O mapa ainda está vazio."
          description="Use a sugestão do plano de contas padrão para começar. Você confere e muda o que precisar."
          action={canEdit ? <button type="button" className={primary} disabled={suggesting} onClick={() => void applySuggestion()}>Usar sugestão</button> : undefined}
        />
      ) : view.hasProposals && canEdit ? (
        <div><button type="button" className={secondary} disabled={suggesting} onClick={() => void applySuggestion()}>Usar sugestão</button></div>
      ) : null}

      <DefaultCostCenter view={view} centers={centers} canEdit={canEdit} onSave={(id) => run(() => savePartnerDefaultCostCenter(clientId, { costCenterId: id }))} />

      {MAP_PATHS.map((p) => (
        <section key={p.path} aria-labelledby={`mapa-${p.path}`} className="rounded-md border border-border bg-card p-4">
          <h2 id={`mapa-${p.path}`} className="text-base font-semibold">{p.label}</h2>
          <p className="text-sm text-muted-foreground">{p.help}</p>
          {p.path === 'Settlement' && accounts.filter((a) => accountAllowed('Settlement', a)).length === 0 ? (
            <p className="mt-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">Não há conta do grupo Fora da DRE no plano de contas. Crie a conta transitória em Financeiro → Plano de contas.</p>
          ) : null}
          <div className="mt-3 space-y-2">
            {view.rows.filter((r) => r.path === p.path).map((row) => (
              <RuleRow key={`${row.lineType}|${row.category ?? ''}`} clientId={clientId} row={row} accounts={accounts} centers={centers} canEdit={canEdit} apply={apply} />
            ))}
          </div>
          {canEdit ? <AddCategory clientId={clientId} path={p.path} accounts={accounts} centers={centers} apply={apply} /> : null}
        </section>
      ))}

      <AccountKeys clientId={clientId} keys={view.accountKeys} banks={banks} canEdit={canEdit} run={run} />
    </div>
  )
}

function DefaultCostCenter({ view, centers, canEdit, onSave }: { view: PartnerAccountMapView; centers: CostCenterDetail[]; canEdit: boolean; onSave: (id: string) => Promise<void> }) {
  const [value, setValue] = useState(view.defaultCostCenterId ?? '')
  return (
    <section aria-labelledby="mapa-centro-padrao" className={'rounded-md border border-border bg-card p-4 ' + (view.defaultCostCenterId ? '' : 'border-l-4 border-l-warn')}>
      <div className="flex items-center gap-2">
        <h2 id="mapa-centro-padrao" className="text-base font-semibold">Centro de custo padrão do aplicativo</h2>
        <Dica nome="Centro de custo padrão" texto="Recebe a linha que não tem contrato, como o repasse de um bônus de campanha. É obrigatório." />
        {!view.defaultCostCenterId ? <StatusChip tone="warn">Obrigatório</StatusChip> : null}
      </div>
      <div className="mt-2 flex flex-wrap items-end gap-2">
        <label className="min-w-64 flex-1 text-sm font-semibold">
          Centro de custo
          <select className={field + ' mt-1 font-normal'} value={value} disabled={!canEdit} onChange={(e) => setValue(e.target.value)}>
            <option value="">Escolha um centro de custo</option>
            {centers.map((c) => <option key={c.id} value={c.id}>{c.code} {c.name}</option>)}
          </select>
        </label>
        {canEdit ? <button type="button" className={primary} disabled={!value || value === view.defaultCostCenterId} onClick={() => void onSave(value)}>Salvar centro de custo</button> : null}
      </div>
      {centers.length === 0 ? <p className="mt-2 text-sm text-muted-foreground">Não há centro de custo ativo. Crie um em Financeiro → Centros de custo.</p> : null}
    </section>
  )
}

function RuleRow({ clientId, row, accounts, centers, canEdit, apply }: {
  clientId: string
  row: PartnerMapRow
  accounts: AccountDetail[]
  centers: CostCenterDetail[]
  canEdit: boolean
  apply: (run: () => Promise<PartnerAccountMapView>) => Promise<PartnerAccountMapView>
}) {
  const [accountId, setAccountId] = useState(row.accountId ?? '')
  const [centerId, setCenterId] = useState(row.costCenterId ?? '')
  const [error, setError] = useState<string>()
  const [needsConfirm, setNeedsConfirm] = useState(false)
  const status = rowStatus(row)
  const options = accounts.filter((a) => accountAllowed(row.path, a))
  const dirty = accountId !== (row.accountId ?? '') || centerId !== (row.costCenterId ?? '') || row.status === 'proposal'

  const save = async (confirmDoubleCount: boolean) => {
    setError(undefined)
    try {
      await apply(() => savePartnerAccountRule(clientId, { path: row.path, lineType: row.lineType, category: row.category ?? null, accountId, costCenterId: centerId || null, confirmDoubleCount }))
      setNeedsConfirm(false)
    } catch (e) {
      if (e instanceof ApiError && e.code === DOUBLE_COUNT_CODE) setNeedsConfirm(true)
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    }
  }
  const remove = async () => {
    setError(undefined)
    try {
      if (row.id) await apply(() => deletePartnerAccountRule(clientId, row.id!))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível remover. Tente de novo.')
    }
  }

  const label = LINE_TYPE_LABELS[row.lineType] ?? row.lineType
  const band = row.status === 'pending' ? 'border-l-4 border-l-crit' : row.status === 'suggested' || row.status === 'proposal' ? 'border-l-4 border-l-warn' : ''
  return (
    <div className={'rounded-md border border-border p-3 ' + band}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-semibold">{label}</span>
        <span className="font-mono text-xs text-muted-foreground">{row.lineType}</span>
        {row.category ? <span className="rounded-md bg-muted px-1.5 py-0.5 font-mono text-xs">categoria: {row.category}</span> : null}
        <StatusChip tone={status.tone}>{status.chip}</StatusChip>
      </div>
      <div className="mt-2 grid gap-2 sm:grid-cols-2">
        <label className="text-sm font-semibold">
          Conta
          <select className={field + ' mt-1 font-normal'} value={accountId} disabled={!canEdit} onChange={(e) => setAccountId(e.target.value)}>
            <option value="">Escolha uma conta</option>
            {options.map((a) => <option key={a.id} value={a.id}>{a.code} {a.name}</option>)}
          </select>
        </label>
        <label className="text-sm font-semibold">
          Centro de custo
          <select className={field + ' mt-1 font-normal'} value={centerId} disabled={!canEdit} onChange={(e) => setCenterId(e.target.value)}>
            <option value="">Usar o padrão do aplicativo</option>
            {row.costCenterInactive && row.costCenterId ? <option value={row.costCenterId}>{row.costCenterLabel ?? 'Centro inativo'} (inativo)</option> : null}
            {centers.map((c) => <option key={c.id} value={c.id}>{c.code} {c.name}</option>)}
          </select>
        </label>
      </div>
      {row.costCenterInactive ? <p role="note" className="mt-2 text-sm text-crit">O centro de custo desta linha está inativo. O aplicativo é recusado até você escolher outro.</p> : null}
      {canEdit ? (
        <div className="mt-2 flex flex-wrap items-center gap-2">
          <button type="button" className={primary} disabled={!accountId || !dirty} onClick={() => void save(false)}>Salvar mapa</button>
          {row.id && row.category ? <button type="button" className={secondary} onClick={() => void remove()}>Remover categoria</button> : null}
          {row.id && !row.category ? <button type="button" className={secondary} onClick={() => void remove()}>Limpar mapa</button> : null}
        </div>
      ) : null}
      {needsConfirm ? (
        <div role="alert" className="mt-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
          <p className="font-semibold">{DOUBLE_COUNT_TITLE}</p>
          <p>A mesma categoria iria para conta de resultado no Título e no Fechamento. Confirme só se for isso mesmo.</p>
          <button type="button" className={secondary + ' mt-2'} onClick={() => void save(true)}>Confirmar e salvar</button>
        </div>
      ) : null}
      <InlineError id={`mapa-erro-${row.path}-${row.lineType}-${row.category ?? ''}`} message={error} />
    </div>
  )
}

function AddCategory({ clientId, path, accounts, centers, apply }: {
  clientId: string
  path: string
  accounts: AccountDetail[]
  centers: CostCenterDetail[]
  apply: (run: () => Promise<PartnerAccountMapView>) => Promise<PartnerAccountMapView>
}) {
  const types = (MAP_TYPES[path] ?? [])
  const [lineType, setLineType] = useState(types[0] ?? '')
  const [category, setCategory] = useState('')
  const [accountId, setAccountId] = useState('')
  const [centerId, setCenterId] = useState('')
  const [error, setError] = useState<string>()
  const [needsConfirm, setNeedsConfirm] = useState(false)
  const valid = CATEGORY_PATTERN.test(category) && !!accountId && !!lineType

  const save = async (confirmDoubleCount: boolean) => {
    setError(undefined)
    try {
      await apply(() => savePartnerAccountRule(clientId, { path: path as 'Receivable', lineType, category, accountId, costCenterId: centerId || null, confirmDoubleCount }))
      setCategory('')
      setAccountId('')
      setCenterId('')
      setNeedsConfirm(false)
    } catch (e) {
      if (e instanceof ApiError && e.code === DOUBLE_COUNT_CODE) setNeedsConfirm(true)
      else setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    }
  }
  return (
    <details className="mt-3 rounded-md border border-border p-3">
      <summary className="cursor-pointer text-sm font-semibold">Adicionar categoria</summary>
      <div className="mt-2 grid gap-2 sm:grid-cols-2">
        <label className="text-sm font-semibold">
          Tipo de linha
          <select className={field + ' mt-1 font-normal'} value={lineType} onChange={(e) => setLineType(e.target.value)}>
            {types.map((t) => <option key={t} value={t}>{LINE_TYPE_LABELS[t] ?? t}</option>)}
          </select>
        </label>
        <label className="text-sm font-semibold">
          <span className="inline-flex items-center gap-2">Categoria <Dica nome="Categoria" texto={CATEGORY_DICA} /></span>
          <input className={field + ' mt-1 font-mono font-normal'} value={category} maxLength={40} placeholder="marketplace" autoComplete="off" onChange={(e) => setCategory(e.target.value.trim())} />
        </label>
        <label className="text-sm font-semibold">
          Conta
          <select className={field + ' mt-1 font-normal'} value={accountId} onChange={(e) => setAccountId(e.target.value)}>
            <option value="">Escolha uma conta</option>
            {accounts.filter((a) => accountAllowed(path, a)).map((a) => <option key={a.id} value={a.id}>{a.code} {a.name}</option>)}
          </select>
        </label>
        <label className="text-sm font-semibold">
          Centro de custo
          <select className={field + ' mt-1 font-normal'} value={centerId} onChange={(e) => setCenterId(e.target.value)}>
            <option value="">Usar o padrão do aplicativo</option>
            {centers.map((c) => <option key={c.id} value={c.id}>{c.code} {c.name}</option>)}
          </select>
        </label>
      </div>
      {category && !CATEGORY_PATTERN.test(category) ? <p className="mt-1 text-sm text-crit">Use letras minúsculas, números e _, começando por letra.</p> : null}
      <div className="mt-2"><button type="button" className={primary} disabled={!valid} onClick={() => void save(false)}>Salvar categoria</button></div>
      {needsConfirm ? (
        <div role="alert" className="mt-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
          <p className="font-semibold">{DOUBLE_COUNT_TITLE}</p>
          <p>A mesma categoria iria para conta de resultado no Título e no Fechamento. Confirme só se for isso mesmo.</p>
          <button type="button" className={secondary + ' mt-2'} onClick={() => void save(true)}>Confirmar e salvar</button>
        </div>
      ) : null}
      <InlineError id={`mapa-nova-${path}`} message={error} />
    </details>
  )
}

/** Tipos por caminho, os mesmos do servidor (PartnerLineTypes). */
const MAP_TYPES: Record<string, string[]> = {
  Receivable: ['receita_propria', 'repasse_terceiros'],
  Settlement: ['recebimento', 'adiantamento_cliente', 'repasse_terceiros', 'taxa_gateway', 'ajuste'],
  Closing: ['receita', 'deducao_imposto', 'custo_repasse', 'taxa', 'ajuste'],
}

function AccountKeys({ clientId, keys, banks, canEdit, run }: {
  clientId: string
  keys: PartnerAccountKeyRow[]
  banks: BankAccountDetail[]
  canEdit: boolean
  run: (action: () => Promise<PartnerAccountMapView>) => Promise<void>
}) {
  const [newKey, setNewKey] = useState('')
  const [newBank, setNewBank] = useState('')
  return (
    <section aria-labelledby="mapa-contas-fin" className="rounded-md border border-border bg-card p-4">
      <div className="flex items-center gap-2">
        <h2 id="mapa-contas-fin" className="text-base font-semibold">Contas financeiras</h2>
        <Dica nome="Chave de conta" texto={ACCOUNT_KEY_DICA} />
      </div>
      <p className="text-sm text-muted-foreground">Ligue cada chave de conta do aplicativo a uma conta do ERP. Lotes e títulos liquidados nessa chave usam essa conta.</p>
      {keys.length === 0 ? <p className="mt-2 text-sm text-muted-foreground">Nenhuma chave ainda. Quando o aplicativo enviar uma, ela aparece aqui como pendente; você também pode cadastrar antes.</p> : null}
      <div className="mt-3 space-y-2">
        {keys.map((k) => <AccountKeyRow key={k.accountKey} clientId={clientId} item={k} banks={banks} canEdit={canEdit} run={run} />)}
      </div>
      {canEdit ? (
        <div className="mt-3 grid gap-2 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
          <label className="text-sm font-semibold">
            Nova chave de conta
            <input className={field + ' mt-1 font-mono font-normal'} value={newKey} maxLength={40} placeholder="bank_main" autoComplete="off" onChange={(e) => setNewKey(e.target.value.trim())} />
          </label>
          <label className="text-sm font-semibold">
            Conta financeira
            <select className={field + ' mt-1 font-normal'} value={newBank} onChange={(e) => setNewBank(e.target.value)}>
              <option value="">Escolha uma conta</option>
              {banks.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
            </select>
          </label>
          <button type="button" className={primary} disabled={!ACCOUNT_KEY_PATTERN.test(newKey) || !newBank}
            onClick={() => void run(async () => { const v = await savePartnerAccountKey(clientId, { accountKey: newKey, bankAccountId: newBank }); setNewKey(''); setNewBank(''); return v })}>
            Ligar chave
          </button>
        </div>
      ) : null}
      {banks.length === 0 ? <p className="mt-2 text-sm text-muted-foreground">Não há conta financeira ativa. Crie uma em Financeiro → Contas e caixas.</p> : null}
    </section>
  )
}

function AccountKeyRow({ clientId, item, banks, canEdit, run }: {
  clientId: string
  item: PartnerAccountKeyRow
  banks: BankAccountDetail[]
  canEdit: boolean
  run: (action: () => Promise<PartnerAccountMapView>) => Promise<void>
}) {
  const [bankId, setBankId] = useState(item.bankAccountId ?? '')
  const pending = !item.bankAccountId
  const chip = item.bankAccountInactive ? <StatusChip tone="crit">Conta inativa</StatusChip> : pending
    ? <StatusChip tone="crit">{item.pendingSince ? `Pendente: o aplicativo enviou em ${new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', timeZone: 'America/Sao_Paulo' }).format(new Date(item.pendingSince))}` : 'Pendente'}</StatusChip>
    : <StatusChip tone="ok">Ligada</StatusChip>
  return (
    <div className={'rounded-md border border-border p-3 ' + (pending ? 'border-l-4 border-l-crit' : '')}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-mono text-sm font-semibold">{item.accountKey}</span>
        {chip}
      </div>
      <div className="mt-2 flex flex-wrap items-end gap-2">
        <label className="min-w-64 flex-1 text-sm font-semibold">
          Conta financeira
          <select className={field + ' mt-1 font-normal'} value={bankId} disabled={!canEdit} onChange={(e) => setBankId(e.target.value)}>
            <option value="">Escolha uma conta</option>
            {banks.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
          </select>
        </label>
        {canEdit ? <button type="button" className={primary} disabled={!bankId || bankId === item.bankAccountId} onClick={() => void run(() => savePartnerAccountKey(clientId, { accountKey: item.accountKey, bankAccountId: bankId }))}>Ligar chave</button> : null}
        {canEdit && item.id ? <button type="button" className={secondary} onClick={() => void run(() => deletePartnerAccountKey(clientId, item.id!))}>Desligar chave</button> : null}
      </div>
    </div>
  )
}
