import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { createPayable, createPayableInstallments, listFinanceSuppliers, previewReceivableSplit, useListAccounts, useListCostCenters, useListPaymentTerms } from '@/api/generated/bemaqui'
import { type AccountDetail, AccountType } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { ToggleGroup } from '@/components/form/choice'
import { type ComboOption, Combobox } from '@/components/form/combobox'
import { Field, FormActions, FormError, FormGridItem, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { DateInput, MoneyInput } from '@/components/form/inputs'
import { UnsavedChangesGuard } from '@/components/form/UnsavedChangesGuard'
import { FormLayout } from '@/components/layout/form-layout'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { formatDate } from '@/lib/format'
import { useQuickCreate } from '@/pages/quick-create/use-quick-create'
import { PageHeading } from '@/shell/PageHeading'
import { today, toNumber } from '../receivables/receivables'
import { emptyMethod, type MethodDraft, PAYABLE_DICAS, suggestCostType, toDetails, type RetentionDraft } from './payables'
import { type ProjectCost, ProjectCostFields } from './ProjectCostFields'
import { PaymentMethodFields } from './PaymentMethodFields'
import { RetentionFields } from './RetentionFields'

type Supplier = ComboOption & { termId: string | null }

const searchSuppliers = async (term: string): Promise<Supplier[]> =>
  (await listFinanceSuppliers({ q: term })).map((s) => ({ id: s.id, label: s.name, hint: s.document ?? undefined, termId: s.defaultPaymentTermId }))

/** Novo título a pagar (FIN-02 CA 1 a 6): seções Fornecedor e conta, Valor e vencimento, Retenções e Forma de pagamento. */
export function NewPayablePage() {
  const accounts = useListAccounts()
  const centers = useListCostCenters()
  const terms = useListPaymentTerms({ pageSize: 100 })
  if (accounts.isPending || centers.isPending || terms.isPending) return <Skeleton className="h-96 max-w-4xl" />
  if (accounts.isError || centers.isError || terms.isError) return <ErrorState onRetry={() => { void accounts.refetch(); void centers.refetch(); void terms.refetch() }} />
  const expense = accounts.data.filter((a) => a.type !== 'Revenue' && a.acceptsEntries && a.isActive)
  return (
    <PayableForm
      accounts={expense.map((a) => ({ id: a.id, label: `${a.code} ${a.name}` }))}
      centers={centers.data.filter((c) => c.isActive).map((c) => ({ id: c.id, label: c.name }))}
      terms={terms.data.items.filter((t) => t.isActive).map((t) => ({ id: t.id, label: t.name }))}
    />
  )
}

interface Option { id: string; label: string }

interface Draft {
  supplier: Supplier | null
  description: string
  accountId: string
  costCenterId: string
  amount: string | null
  issueDate: string
  dueDate: string
  mode: 'single' | 'split'
  termId: string
  baseDate: string
  retentions: RetentionDraft
  method: MethodDraft
  projectCost: ProjectCost
}

function PayableForm({ accounts, centers, terms }: { accounts: Option[]; centers: Option[]; terms: Option[] }) {
  const navigate = useNavigate()
  const idempotency = useIdempotencyKey()
  // Pré-preenchido pelo próximo passo do pagamento (recolhimento de retenções, FIN-03a CA 19).
  const search = useSearch({ strict: false }) as { descricao?: unknown; valor?: unknown; vencimento?: unknown }
  // O router converte "599.6" em número; normaliza tudo para texto antes de usar no formulário.
  const text = (v: unknown) => (v === undefined || v === null || v === '' ? undefined : String(v))
  const prefill = { descricao: text(search.descricao), valor: text(search.valor), vencimento: text(search.vencimento) }
  const [initial] = useState<Draft>(() => ({
    supplier: null, description: prefill.descricao ?? '', accountId: '', costCenterId: '', amount: prefill.valor ?? null, issueDate: today(), dueDate: prefill.vencimento ?? '', mode: 'single', termId: '', baseDate: today(),
    retentions: { iss: null, inss: null, ir: null, pcc: null }, method: emptyMethod(), projectCost: { project: null, costType: '' },
  }))
  const [draft, setDraft] = useState(initial)
  const [submitted, setSubmitted] = useState(false)
  const [server, setServer] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const set = (patch: Partial<Draft>) => { setServer(null); setDraft((d) => ({ ...d, ...patch })) }
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const amount = toNumber(draft.amount)
  const split = draft.mode === 'split'
  const preview = useQuery({
    queryKey: ['payable-split-preview', draft.termId, draft.amount, draft.baseDate],
    queryFn: () => previewReceivableSplit({ paymentTermId: draft.termId, amount, baseDate: draft.baseDate }),
    enabled: split && !!draft.termId && amount > 0 && !!draft.baseDate,
  })

  const local: Partial<Record<string, string>> = {}
  if (!draft.supplier) local.partyId = 'Escolha o fornecedor.'
  if (!draft.description.trim()) local.description = 'Informe a descrição.'
  if (!draft.accountId) local.accountId = 'Escolha a conta.'
  if (!(amount > 0)) local.amount = 'Informe um valor maior que zero.'
  if (!split && !draft.dueDate) local.dueDate = 'Informe o vencimento.'
  if (split && !draft.termId) local.paymentTermId = 'Escolha a condição de pagamento.'
  if (draft.projectCost.project && !draft.projectCost.costType) local.costType = 'Informe a natureza do custo do projeto.'
  const errors: Partial<Record<string, string>> = { ...(submitted ? local : {}), ...Object.fromEntries(Object.entries(server?.fields ?? {}).map(([k, v]) => [k, v[0]])) }

  const save = async () => {
    setSubmitted(true)
    if (Object.keys(local).length || !draft.supplier) return false
    const r = draft.retentions
    const common = {
      partyId: draft.supplier.id, description: draft.description.trim(), accountId: draft.accountId, costCenterId: draft.costCenterId || null, amount, issueDate: draft.issueDate,
      retentionIss: toNumber(r.iss), retentionInss: toNumber(r.inss), retentionIr: toNumber(r.ir), retentionPcc: toNumber(r.pcc), paymentDetails: toDetails(draft.method),
      projectId: draft.projectCost.project?.id ?? null, costType: draft.projectCost.project ? draft.projectCost.costType || null : null,
    }
    try {
      const saved = split
        ? await createPayableInstallments({ ...common, paymentTermId: draft.termId, baseDate: draft.baseDate }, idempotency.options)
        : await createPayable({ ...common, dueDate: draft.dueDate }, idempotency.options)
      notifySuccess(saved.items.length > 1 ? `${saved.items.length} títulos a pagar salvos` : 'Título a pagar salvo')
      idempotency.renew()
      await navigate({ to: '/app/financeiro/pagar/$id', params: { id: saved.items[0].id }, search: { novo: '1' }, ignoreBlocker: true } as never)
      return true
    } catch (e) {
      setServer(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o título.', fields: {} })
      return false
    }
  }

  const codeOf = (id: string) => accounts.find((a) => a.id === id)?.label.split(' ')[0]
  const suggested = suggestCostType(codeOf(draft.accountId))
  const chooseAccount = (accountId: string, code = codeOf(accountId)) => set({ accountId, projectCost: draft.projectCost.project && !draft.projectCost.costType ? { ...draft.projectCost, costType: suggestCostType(code) ?? '' } : draft.projectCost })

  const chooseSupplier = (option: ComboOption | null) => {
    const supplier = option as Supplier | null
    set({ supplier, termId: draft.termId || supplier?.termId || '' })
  }
  // Cadastro rápido (UX-02): o fornecedor ou a condição criada já fica escolhida; o resto do título continua como estava.
  const quickSupplier = useQuickCreate('supplier', (o) => chooseSupplier({ id: o.id, label: o.label, hint: o.hint, termId: null } as ComboOption))
  const quickTerm = useQuickCreate('paymentTerm', (o) => set({ termId: o.id }))
  // UX-02b: conta (já do tipo despesa) e centro de custo. Conta que não serve ao título fica cadastrada, mas não é escolhida (CA 4).
  const quickAccount = useQuickCreate('account', (o) => {
    const account = o.raw as AccountDetail
    if (account.type === AccountType.Revenue || !account.acceptsEntries) {
      notifyError(`A conta ${o.label} foi cadastrada, mas não serve aqui: o título a pagar usa conta de despesa, investimento ou financiamento que aceite lançamentos.`)
      return
    }
    chooseAccount(account.id, account.code)
  }, { params: { accountType: AccountType.Expense } })
  const quickCenter = useQuickCreate('costCenter', (o) => set({ costCenterId: o.id }))

  return (
    <>
      <PageHeading title="Novo título a pagar" description="O pagamento sai depois, pela ordem de pagamento aprovada." />
      {/* Padrão de layout (ADR 0044): coluna à esquerda, uma grade de 12 trilhas por seção e a barra de ações presa acima do dock. */}
      <FormLayout>
      <form noValidate onSubmit={(e) => { e.preventDefault(); void save() }} className="space-y-5">
        <UnsavedChangesGuard when={dirty} onSave={save} />
        {quickSupplier.panel}{quickTerm.panel}{quickAccount.panel}{quickCenter.panel}
        <FormError message={server && Object.keys(server.fields).length === 0 ? server.message : undefined} />
        {/* Fornecedor 6 · Descrição 6 / Conta 6 · Centro de custo 6 */}
        <FormSection title="Fornecedor e conta" grid="form">
          <Field label="Fornecedor" required size="lg" error={errors.partyId} hint="Fornecedores e instaladores ativos." action={quickSupplier.button}>
            {(p) => <Combobox {...p} queryKey={['finance-suppliers']} search={searchSuppliers} value={draft.supplier?.id ?? null} selected={draft.supplier} placeholder="Busque pelo nome ou CNPJ" onChange={chooseSupplier}
              onCreate={quickSupplier.onCreate} createLabel={quickSupplier.createLabel} />}
          </Field>
          <Field label="Descrição" required size="lg" error={errors.description}>{(p) => <input {...p} value={draft.description} maxLength={200} onChange={(e) => set({ description: e.target.value })} className={inputClass} />}</Field>
          <Field label="Conta" required size="lg" error={errors.accountId} hint="Despesa, investimento ou financiamento." action={quickAccount.button}>
            {(p) => <select {...p} value={draft.accountId} onChange={(e) => chooseAccount(e.target.value)} className={inputClass}><option value="">Escolha</option>{accounts.map((a) => <option key={a.id} value={a.id}>{a.label}</option>)}</select>}
          </Field>
          <Field label="Centro de custo" size="lg" error={errors.costCenterId} action={quickCenter.button}>
            {(p) => <select {...p} value={draft.costCenterId} onChange={(e) => set({ costCenterId: e.target.value })} className={inputClass}><option value="">Sem centro de custo</option>{centers.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}</select>}
          </Field>
        </FormSection>
        <FormSection title="Projeto" grid="form">
          <ProjectCostFields value={draft.projectCost} onChange={(projectCost) => set({ projectCost })} suggested={suggested} errors={errors} />
        </FormSection>
        {/* Valor 3 · Emissão 3 · Forma 6 / Condição 6 · Data base 3 (ou Vencimento 3) / parcelas */}
        <FormSection title="Valor e vencimento" grid="form">
          <Field label="Valor" required size="sm" error={errors.amount}>{(p) => <MoneyInput {...p} value={draft.amount} onChange={(v) => set({ amount: v })} />}</Field>
          <Field label="Emissão" required size="sm" error={errors.issueDate}>{(p) => <DateInput {...p} value={draft.issueDate} onChange={(issueDate) => set({ issueDate })} />}</Field>
          <FormGridItem size="lg" className="space-y-1">
            <span className="block text-sm font-medium">Forma</span>
            <ToggleGroup label="Forma" value={draft.mode} onChange={(mode) => set({ mode })} options={[{ value: 'single', label: 'Título único' }, { value: 'split', label: 'Parcelar pela condição' }]} />
          </FormGridItem>
          {split ? (
            <>
              <Field label="Condição de pagamento" required size="lg" error={errors.paymentTermId} action={quickTerm.button}>
                {(p) => <select {...p} value={draft.termId} onChange={(e) => set({ termId: e.target.value })} className={inputClass}><option value="">Escolha</option>{terms.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}</select>}
              </Field>
              <Field label="Data base" required size="sm">{(p) => <DateInput {...p} value={draft.baseDate} onChange={(baseDate) => set({ baseDate })} />}</Field>
            </>
          ) : (
            <Field label="Vencimento" required size="sm" error={errors.dueDate}>{(p) => <DateInput {...p} value={draft.dueDate} onChange={(dueDate) => set({ dueDate })} />}</Field>
          )}
          {split && preview.data ? (
            <FormGridItem>
              <table className="w-full text-sm" aria-label="Parcelas que serão lançadas">
                <thead className="text-xs text-muted-foreground"><tr><th className="py-1 text-left">Parcela</th><th className="py-1 text-left">Vencimento</th><th className="py-1 text-right">Valor</th></tr></thead>
                <tbody>{preview.data.map((p) => <tr key={p.number} className="border-t border-border"><td className="py-1">{p.number}/{preview.data.length}</td><td className="py-1 tabular-nums">{formatDate(p.dueDate)}</td><td className="py-1 text-right"><Money value={p.amount} /></td></tr>)}</tbody>
              </table>
            </FormGridItem>
          ) : null}
        </FormSection>
        <FormSection title="Retenções" description={PAYABLE_DICAS.retencoes} grid="form">
          <RetentionFields value={draft.retentions} onChange={(retentions) => set({ retentions })} amount={amount} errors={errors} />
        </FormSection>
        {/* Sem grade na seção: o PaymentMethodFields traz a própria (os campos mudam com o tipo, e ele também vive no SidePanel). */}
        <FormSection title="Forma de pagamento" grid="none">
          <PaymentMethodFields value={draft.method} onChange={(method) => set({ method })} errors={errors} />
        </FormSection>
        <FormActions sticky dirty={dirty}>
          <Link to="/app/financeiro/pagar" className="rounded-md border border-border px-3 py-2 text-center text-sm font-semibold">Voltar</Link>
          <button type="submit" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">{split ? 'Salvar títulos a pagar' : 'Salvar título a pagar'}</button>
        </FormActions>
      </form>
      </FormLayout>
    </>
  )
}
