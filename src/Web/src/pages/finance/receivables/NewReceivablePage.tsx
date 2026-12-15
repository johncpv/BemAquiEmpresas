import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { createReceivable, createReceivableInstallments, listFinanceCustomers, previewReceivableSplit, useListAccounts, useListCostCenters, useListPaymentTerms } from '@/api/generated/bemaqui'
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
import { type ProjectCost, ProjectCostFields } from '../payables/ProjectCostFields'
import { receivablePrefill, today } from './receivables'

type Customer = ComboOption & { termId: string | null }

const searchCustomers = async (term: string): Promise<Customer[]> =>
  (await listFinanceCustomers({ q: term })).map((c) => ({ id: c.id, label: c.name, hint: c.document ?? undefined, termId: c.defaultPaymentTermId }))

interface Draft {
  customer: Customer | null
  description: string
  accountId: string
  costCenterId: string
  amount: string | null
  issueDate: string
  dueDate: string
  mode: 'single' | 'split'
  termId: string
  baseDate: string
  projectCost: ProjectCost
}

/** Novo título a receber (FIN-01 CA 1 a 5): página em seções; parcelar pela condição do cliente, com a prévia do servidor. */
export function NewReceivablePage() {
  const accounts = useListAccounts()
  const centers = useListCostCenters()
  const terms = useListPaymentTerms({ pageSize: 100 })
  if (accounts.isPending || centers.isPending || terms.isPending) return <Skeleton className="h-96 max-w-4xl" />
  if (accounts.isError || centers.isError || terms.isError) return <ErrorState onRetry={() => { void accounts.refetch(); void centers.refetch(); void terms.refetch() }} />
  const revenue = accounts.data.filter((a) => a.type === 'Revenue' && a.acceptsEntries && a.isActive)
  return (
    <ReceivableForm
      accounts={revenue.map((a) => ({ id: a.id, label: `${a.code} ${a.name}`, code: a.code }))}
      centers={centers.data.filter((c) => c.isActive).map((c) => ({ id: c.id, label: c.name }))}
      terms={terms.data.items.filter((t) => t.isActive).map((t) => ({ id: t.id, label: t.name }))}
    />
  )
}

interface FormProps {
  accounts: { id: string; label: string; code: string }[]
  centers: { id: string; label: string }[]
  terms: { id: string; label: string }[]
}

function ReceivableForm({ accounts, centers, terms }: FormProps) {
  const navigate = useNavigate()
  const idempotency = useIdempotencyKey()
  // PAT-02 CA 7: a venda do bem abre esta tela já com o comprador, o valor, a data e a descrição; grava só com "Salvar" daqui.
  const prefill = receivablePrefill(useSearch({ strict: false }) as Record<string, unknown>)
  const [initial] = useState<Draft>(() => ({
    customer: prefill.customer, description: prefill.description, accountId: accounts.find((a) => a.code === '1.1')?.id ?? accounts[0]?.id ?? '', costCenterId: '', amount: prefill.amount,
    issueDate: prefill.issueDate ?? today(), dueDate: '', mode: 'single', termId: '', baseDate: prefill.issueDate ?? today(), projectCost: { project: null, costType: '' },
  }))
  const [draft, setDraft] = useState(initial)
  const [submitted, setSubmitted] = useState(false)
  const [server, setServer] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const set = (patch: Partial<Draft>) => { setServer(null); setDraft((d) => ({ ...d, ...patch })) }
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const amount = Number(draft.amount ?? 0)
  const split = draft.mode === 'split'
  const preview = useQuery({
    queryKey: ['receivable-split-preview', draft.termId, draft.amount, draft.baseDate],
    queryFn: () => previewReceivableSplit({ paymentTermId: draft.termId, amount, baseDate: draft.baseDate }),
    enabled: split && !!draft.termId && amount > 0 && !!draft.baseDate,
  })

  const local: Partial<Record<string, string>> = {}
  if (!draft.customer) local.partyId = 'Escolha o cliente.'
  if (!draft.description.trim()) local.description = 'Informe a descrição.'
  if (!draft.accountId) local.accountId = 'Escolha a conta de receita.'
  if (!(amount > 0)) local.amount = 'Informe um valor maior que zero.'
  if (!split && !draft.dueDate) local.dueDate = 'Informe o vencimento.'
  if (split && !draft.termId) local.paymentTermId = 'Escolha a condição de pagamento.'
  const errors: Partial<Record<string, string>> = { ...(submitted ? local : {}), ...Object.fromEntries(Object.entries(server?.fields ?? {}).map(([k, v]) => [k, v[0]])) }

  const save = async () => {
    setSubmitted(true)
    if (Object.keys(local).length || !draft.customer) return false
    const common = { partyId: draft.customer.id, description: draft.description.trim(), accountId: draft.accountId, costCenterId: draft.costCenterId || null, projectId: draft.projectCost.project?.id ?? null, amount, issueDate: draft.issueDate }
    try {
      const saved = split
        ? await createReceivableInstallments({ ...common, paymentTermId: draft.termId, baseDate: draft.baseDate }, idempotency.options)
        : await createReceivable({ ...common, dueDate: draft.dueDate }, idempotency.options)
      notifySuccess(saved.items.length > 1 ? `${saved.items.length} títulos a receber salvos` : 'Título a receber salvo')
      idempotency.renew()
      await navigate({ to: '/app/financeiro/receber/$id', params: { id: saved.items[0].id }, search: { novo: '1' }, ignoreBlocker: true } as never)
      return true
    } catch (e) {
      setServer(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o título.', fields: {} })
      return false
    }
  }

  const chooseCustomer = (option: ComboOption | null) => {
    const customer = option as Customer | null
    set({ customer, termId: draft.termId || customer?.termId || '' })
  }
  // Cadastro rápido (UX-02): o cliente ou a condição criada já fica escolhida; o resto do título continua como estava.
  const quickCustomer = useQuickCreate('customer', (o) => chooseCustomer({ id: o.id, label: o.label, hint: o.hint, termId: null } as ComboOption))
  const quickTerm = useQuickCreate('paymentTerm', (o) => set({ termId: o.id }))
  // UX-02b: conta (já do tipo receita) e centro de custo. Conta que não serve ao título fica cadastrada, mas não é escolhida (CA 4).
  const quickAccount = useQuickCreate('account', (o) => {
    const account = o.raw as AccountDetail
    if (account.type !== AccountType.Revenue || !account.acceptsEntries) {
      notifyError(`A conta ${o.label} foi cadastrada, mas não serve aqui: o título a receber usa conta de receita que aceite lançamentos.`)
      return
    }
    set({ accountId: account.id })
  }, { params: { accountType: AccountType.Revenue } })
  const quickCenter = useQuickCreate('costCenter', (o) => set({ costCenterId: o.id }))

  return (
    <>
      <PageHeading title="Novo título a receber" description="Um título só, ou parcelado pela condição de pagamento do cliente." />
      {/* Padrão de layout (ADR 0044): coluna à esquerda, uma grade de 12 trilhas por seção e a barra de ações presa acima do dock. */}
      <FormLayout>
      <form noValidate onSubmit={(e) => { e.preventDefault(); void save() }} className="space-y-5">
        <UnsavedChangesGuard when={dirty} onSave={save} />
        {quickCustomer.panel}{quickTerm.panel}{quickAccount.panel}{quickCenter.panel}
        <FormError message={server && Object.keys(server.fields).length === 0 ? server.message : undefined} />
        {/* Cliente 6 · Descrição 6 / Conta de receita 6 · Centro de custo 6 / Projeto 6 */}
        <FormSection title="Cliente e conta" grid="form">
          <Field label="Cliente" required size="lg" error={errors.partyId} action={quickCustomer.button}>
            {(p) => <Combobox {...p} queryKey={['finance-customers']} search={searchCustomers} value={draft.customer?.id ?? null} selected={draft.customer} placeholder="Busque pelo nome ou CNPJ" onChange={chooseCustomer}
              onCreate={quickCustomer.onCreate} createLabel={quickCustomer.createLabel} />}
          </Field>
          <Field label="Descrição" required size="lg" error={errors.description} hint="Aparece no título e nas parcelas.">
            {(p) => <input {...p} value={draft.description} maxLength={200} onChange={(e) => set({ description: e.target.value })} className={inputClass} />}
          </Field>
          <Field label="Conta de receita" required size="lg" error={errors.accountId} action={quickAccount.button}>
            {(p) => (
              <select {...p} value={draft.accountId} onChange={(e) => set({ accountId: e.target.value })} className={inputClass}>
                <option value="">Escolha</option>
                {accounts.map((a) => <option key={a.id} value={a.id}>{a.label}</option>)}
              </select>
            )}
          </Field>
          <Field label="Centro de custo" size="lg" error={errors.costCenterId} action={quickCenter.button}>
            {(p) => (
              <select {...p} value={draft.costCenterId} onChange={(e) => set({ costCenterId: e.target.value })} className={inputClass}>
                <option value="">Sem centro de custo</option>
                {centers.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}
              </select>
            )}
          </Field>
          <ProjectCostFields value={draft.projectCost} onChange={(projectCost) => set({ projectCost })} withCostType={false} errors={errors} />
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
              <Field label="Condição de pagamento" required size="lg" error={errors.paymentTermId} action={quickTerm.button} hint={draft.customer?.termId && draft.termId === draft.customer.termId ? 'A condição padrão do cliente.' : undefined}>
                {(p) => (
                  <select {...p} value={draft.termId} onChange={(e) => set({ termId: e.target.value })} className={inputClass}>
                    <option value="">Escolha</option>
                    {terms.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}
                  </select>
                )}
              </Field>
              <Field label="Data base" required size="sm" error={errors.baseDate} hint="Os vencimentos contam a partir dela.">{(p) => <DateInput {...p} value={draft.baseDate} onChange={(baseDate) => set({ baseDate })} />}</Field>
            </>
          ) : (
            <Field label="Vencimento" required size="sm" error={errors.dueDate}>{(p) => <DateInput {...p} value={draft.dueDate} onChange={(dueDate) => set({ dueDate })} />}</Field>
          )}
          {split && preview.data ? (
            <FormGridItem>
            <table className="w-full text-sm" aria-label="Parcelas que serão lançadas">
              <thead className="text-xs text-muted-foreground"><tr><th className="py-1 text-left">Parcela</th><th className="py-1 text-left">Vencimento</th><th className="py-1 text-right">Valor</th></tr></thead>
              <tbody>
                {preview.data.map((p) => (
                  <tr key={p.number} className="border-t border-border">
                    <td className="py-1">{p.number}/{preview.data.length}</td>
                    <td className="py-1 tabular-nums">{formatDate(p.dueDate)}</td>
                    <td className="py-1 text-right"><Money value={p.amount} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
            </FormGridItem>
          ) : null}
        </FormSection>
        <FormActions sticky dirty={dirty}>
          <Link to="/app/financeiro/receber" className="rounded-md border border-border px-3 py-2 text-center text-sm font-semibold">Voltar</Link>
          <button type="submit" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">{split ? 'Salvar títulos a receber' : 'Salvar título a receber'}</button>
        </FormActions>
      </form>
      </FormLayout>
    </>
  )
}
