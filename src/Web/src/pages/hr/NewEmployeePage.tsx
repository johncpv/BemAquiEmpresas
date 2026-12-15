import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import { createEmployee, getPositionSalary, useListPositions, useListSchedules } from '@/api/generated/bemaqui'
import type { PositionDetail, PositionSalaryDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormActions, FormError, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { CpfInput, DateInput, MoneyInput } from '@/components/form/inputs'
import { UnsavedChangesGuard } from '@/components/form/UnsavedChangesGuard'
import { FormLayout } from '@/components/layout/form-layout'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { notifySuccess } from '@/components/ui/messages'
import { QuickCreate } from '@/pages/quick-create/QuickCreate'
import { useQuickCreate } from '@/pages/quick-create/use-quick-create'
import { useCan, usePartial } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { type EmployeeDraft, employeeDraftErrors, emptyEmployeeDraft, outsideRange, todayIso, withPosition } from './employee'

/** Novo funcionário (CAD-04b CA 1 a 5): página única com o obrigatório, em Identificação e Contrato. */
export function NewEmployeePage() {
  const { cargo } = useSearch({ strict: false }) as { cargo?: string }
  const navigate = useNavigate()
  const canSensitive = useCan('hr.view_sensitive')
  const positions = useListPositions({ pageSize: 100 })
  // EXE-RH: só com o cadastro de pessoas (sem o RH no plano), a jornada não aparece nem é pedida.
  const partial = usePartial('hr')
  const schedules = useListSchedules({ query: { enabled: !partial } })
  if (!canSensitive) return <EmptyState title="Cadastrar funcionário exige ver dados sensíveis." description="CPF e salário são obrigatórios e protegidos. Peça ao administrador a permissão Ver dados sensíveis do RH." />
  if (positions.isPending || (!partial && schedules.isPending)) return <Skeleton className="h-96 max-w-4xl" />
  if (positions.isError || (!partial && schedules.isError)) return <ErrorState onRetry={() => { void positions.refetch(); void schedules.refetch() }} />
  const active = positions.data.items.filter((p) => p.isActive)
  if (active.length === 0) {
    // UX-02b: o cargo criado aqui já vem escolhido no formulário (?cargo=), como no atalho do painel do cargo.
    return <EmptyState title="Cadastre um cargo antes do funcionário." description="O cargo sugere a jornada e o salário."
      action={(
        <span className="flex flex-wrap items-center gap-4">
          <QuickCreate kind="position" onCreated={(o) => void navigate({ to: '.', search: { cargo: o.id }, replace: true } as never)} />
          <Link to="/app/rh/cargos" className="text-sm font-semibold text-primary">Ir para Cargos</Link>
        </span>
      )} />
  }

  return <NewEmployeeForm initialPositionId={active.some((p) => p.id === cargo) ? cargo : undefined} positions={active} schedules={partial ? null : (schedules.data ?? []).filter((s) => s.isActive)} />
}

interface FormProps {
  /** ?cargo= vindo do painel do cargo: já escolhido, com as sugestões. */
  initialPositionId?: string
  positions: { id: string; name: string; workScheduleId: string | null }[]
  /** null: sem a jornada (EXE-RH, só o cadastro de pessoas). */
  schedules: { id: string; name: string }[] | null
}

function NewEmployeeForm({ initialPositionId, positions, schedules }: FormProps) {
  const navigate = useNavigate()
  const [initial] = useState<EmployeeDraft>(() => emptyEmployeeDraft(todayIso()))
  const [draft, setDraft] = useState(initial)
  const [range, setRange] = useState<PositionSalaryDetail | null>(null)
  const [submitted, setSubmitted] = useState(false)
  const [server, setServer] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const local = employeeDraftErrors(draft)
  const errors: Partial<Record<string, string>> = { ...(submitted ? local : {}), ...Object.fromEntries(Object.entries(server?.fields ?? {}).map(([k, v]) => [k, v[0]])) }
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const set = (patch: Partial<EmployeeDraft>) => { setServer(null); setDraft((d) => ({ ...d, ...patch })) }

  // `known`: o cargo recém-criado no cadastro rápido (a lista desta renderização ainda não o tem).
  const choosePosition = async (id: string, known?: FormProps['positions'][number]) => {
    const position = known ?? positions.find((p) => p.id === id)
    const salary = position ? await getPositionSalary(position.id).catch(() => null) : null
    setRange(salary)
    setServer(null)
    setDraft((d) => withPosition(d, position ? { id: position.id, workScheduleId: position.workScheduleId, referenceSalary: salary?.referenceSalary ?? null } : undefined))
  }

  useEffect(() => {
    if (initialPositionId) void choosePosition(initialPositionId)
    // Só na montagem: o cargo do link é a primeira escolha.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // Cadastro rápido (UX-02b): o cargo criado já fica escolhido e puxa a jornada e o salário de referência, como na escolha manual.
  const quickPosition = useQuickCreate('position', (o) => {
    const p = o.raw as PositionDetail
    void choosePosition(p.id, { id: p.id, name: p.name, workScheduleId: p.workScheduleId ?? null })
  })

  const save = async () => {
    setSubmitted(true)
    if (Object.keys(local).length) return false
    try {
      const saved = await createEmployee({
        name: draft.name.trim(), cpf: draft.cpf, birthDate: draft.birthDate, admissionDate: draft.admissionDate, positionId: draft.positionId,
        workScheduleId: draft.workScheduleId || null, baseSalary: Number(draft.baseSalary), registration: null,
      })
      notifySuccess('Funcionário salvo')
      await navigate({ to: '/app/rh/funcionarios/$id', params: { id: saved.employee.id }, search: { novo: '1' }, ignoreBlocker: true } as never)
      return true
    } catch (e) {
      setServer(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o funcionário.', fields: {} })
      return false
    }
  }

  return (
    <>
      <PageHeading title="Novo funcionário" description="Só o obrigatório. Os dados pessoais você completa depois, na aba própria." />
      {/* Padrão de layout (ADR 0044): coluna à esquerda, uma grade de 12 trilhas por seção e a barra de ações presa acima do dock. */}
      <FormLayout>
      <form noValidate onSubmit={(e) => { e.preventDefault(); void save() }} className="space-y-5">
        <UnsavedChangesGuard when={dirty} onSave={save} />
        {quickPosition.panel}
        <FormError message={server && Object.keys(server.fields).length === 0 ? server.message : undefined} />
        {/* Nome 8 · CPF 4 (span: a linha fecha em 12) / Nascimento 3 */}
        <FormSection title="Identificação" grid="form">
          <Field label="Nome" required size="xl" error={errors.name}>
            {(p) => <input {...p} value={draft.name} maxLength={150} autoComplete="off" onChange={(e) => set({ name: e.target.value })} className={inputClass} />}
          </Field>
          <Field label="CPF" required size="sm" span={{ lg: 4 }} error={errors.cpf}>{(p) => <CpfInput {...p} value={draft.cpf} onChange={(cpf) => set({ cpf })} />}</Field>
          <Field label="Data de nascimento" required size="sm" error={errors.birthDate}>{(p) => <DateInput {...p} value={draft.birthDate} onChange={(birthDate) => set({ birthDate })} />}</Field>
        </FormSection>
        {/* Admissão 3 · Cargo 6 / Jornada 4 · Salário base 3 */}
        <FormSection title="Contrato" grid="form">
          <Field label="Admissão" required size="sm" error={errors.admissionDate}>{(p) => <DateInput {...p} value={draft.admissionDate} onChange={(admissionDate) => set({ admissionDate })} />}</Field>
          <Field label="Cargo" required size="lg" error={errors.positionId} hint="Sugere a jornada e o salário de referência." action={quickPosition.button}>
            {(p) => (
              <select {...p} value={draft.positionId} onChange={(e) => void choosePosition(e.target.value)} className={inputClass}>
                <option value="">Escolha</option>
                {positions.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
              </select>
            )}
          </Field>
          {schedules === null ? null : <Field label="Jornada" size="md" hint={draft.touched.schedule ? undefined : 'A do cargo, enquanto você não trocar.'}>
            {(p) => (
              <select {...p} value={draft.workScheduleId} onChange={(e) => set({ workScheduleId: e.target.value, touched: { ...draft.touched, schedule: true } })} className={inputClass}>
                <option value="">Sem jornada</option>
                {schedules.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            )}
          </Field>}
          <Field label="Salário base" required size="sm" error={errors.baseSalary} warning={outsideRange(draft.baseSalary, range)} hint={draft.touched.salary ? undefined : 'O de referência do cargo, enquanto você não trocar.'}>
            {(p) => <MoneyInput {...p} value={draft.baseSalary} onChange={(baseSalary) => set({ baseSalary, touched: { ...draft.touched, salary: true } })} />}
          </Field>
        </FormSection>
        <FormActions sticky dirty={dirty}>
          <Link to="/app/rh/funcionarios" className="rounded-md border border-border px-3 py-2 text-center text-sm font-semibold">Voltar</Link>
          <button type="submit" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar funcionário</button>
        </FormActions>
      </form>
      </FormLayout>
    </>
  )
}
