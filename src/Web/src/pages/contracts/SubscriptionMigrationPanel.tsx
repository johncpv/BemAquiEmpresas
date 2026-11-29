import { useEffect, useState } from 'react'
import { createSubscriptionMigration, previewSubscriptionMigration, useGetSubscriptionMigration } from '@/api/generated/bemaqui'
import type { MigrationPlan, MigrationTitle, SubscriptionMigrationProposal, SubscriptionMigrationResult } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { DateInput, MoneyInput } from '@/components/form/inputs'
import { Money } from '@/components/ui/money'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useHelp } from '@/help/help-context'
import { formatDate } from '@/lib/format'
import { today } from '../finance/receivables/receivables'
import {
  acceptSuggestions, draftErrors, RECEIVABLE_STATUS_LABEL, initialDraft, isFutureOpen, MIGRATION_DICAS, MIGRATION_STEPS, type MigrationDraft, migrationBody, monthLabel, toMonth,
} from './subscription-migration'

interface Props { contractId: string; open: boolean; onOpenChange: (open: boolean) => void; onDone: (result: SubscriptionMigrationResult) => void }

/**
 * "Transformar em assinatura" (REC-01c): 4 passos (plano, vínculo dos títulos, prévia, confirmar), um por tela no celular. A sugestão de vínculo nunca
 * decide sozinha; a prévia é do servidor (a mesma função do job) e "Criar assinatura" só sai com ela vista. Pede o 2FA pelo diálogo padrão.
 */
export function SubscriptionMigrationPanel({ contractId, open, onOpenChange, onDone }: Props) {
  const query = useGetSubscriptionMigration(contractId, { query: { enabled: open } })
  const { setTab } = useHelp()
  useEffect(() => {
    if (!open) return
    setTab('migrar-assinatura')
    return () => setTab('assinatura')
  }, [open, setTab])

  let body
  if (query.isPending) body = <Skeleton className="h-64" />
  else if (query.isError) body = <ErrorState title="Não foi possível carregar os títulos do contrato." message={query.error instanceof ApiError ? query.error.message : 'Confira a conexão e tente de novo.'} onRetry={() => query.refetch()} />
  else if (query.data.blocker) body = <EmptyState title={query.data.blocker} description="Para vender um plano novo, adicione o plano no orçamento antes de aprovar." />
  else body = <Wizard key={query.dataUpdatedAt} proposal={query.data} contractId={contractId} onDone={onDone} />

  return (
    <SidePanel open={open} onOpenChange={onOpenChange} title="Transformar em assinatura" description="O ERP passa a cobrar sozinho, sem gerar de novo o que já foi lançado.">
      {body}
    </SidePanel>
  )
}

function Wizard({ proposal, contractId, onDone }: { proposal: SubscriptionMigrationProposal; contractId: string; onDone: Props['onDone'] }) {
  const [step, setStep] = useState(0)
  const [d, setD] = useState<MigrationDraft>(() => initialDraft(proposal))
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [message, setMessage] = useState<string>()
  const [plan, setPlan] = useState<MigrationPlan>()
  const [busy, setBusy] = useState(false)
  const { options, renew } = useIdempotencyKey()
  const now = today()
  const set = <K extends keyof MigrationDraft>(k: K, v: MigrationDraft[K]) => { setD((x) => ({ ...x, [k]: v })); setPlan(undefined) }
  const setLink = (id: string, patch: Partial<MigrationDraft['links'][string]>) => {
    setD((x) => ({ ...x, links: { ...x.links, [id]: { ...x.links[id], ...patch } } }))
    setPlan(undefined)
  }

  const fail = (e: unknown, fallback: string) => {
    if (e instanceof ApiError) {
      setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0] ?? ''])))
      setMessage(e.message)
    } else setMessage(fallback)
  }

  const preview = async () => {
    setMessage(undefined)
    const local = draftErrors(d)
    setErrors(local)
    if (Object.keys(local).length > 0) {
      setStep(local.links ? 1 : 0)
      return
    }
    setBusy(true)
    try {
      setPlan(await previewSubscriptionMigration(contractId, migrationBody(d)))
      setStep(2)
    } catch (e) { fail(e, 'Não foi possível calcular a prévia.') } finally { setBusy(false) }
  }

  const create = async () => {
    if (!plan) return
    setMessage(undefined)
    setBusy(true)
    try {
      const result = await createSubscriptionMigration(contractId, migrationBody(d, plan.billingStart), options)
      renew()
      onDone(result)
    } catch (e) {
      // A prévia mudou (outro usuário, data): volta para a prévia, que precisa ser vista de novo.
      if (e instanceof ApiError && e.code === 'confirmation_required') { setPlan(undefined); setStep(2) }
      fail(e, 'Não foi possível criar a assinatura.')
    } finally { setBusy(false) }
  }

  const field = (name: string, label: string, input: React.ReactNode) => (
    <label className="block space-y-1 text-xs font-medium">
      <span>{label}</span>
      {input}
      {errors[name] ? <span role="alert" className="block text-xs text-crit-ink">{errors[name]}</span> : null}
    </label>
  )

  return (
    <div className="space-y-4 text-sm">
      <ol className="flex flex-wrap gap-2" aria-label="Passos">
        {MIGRATION_STEPS.map((label, i) => (
          <li key={label} aria-current={i === step ? 'step' : undefined}
            className={`rounded-full border px-3 py-1 text-xs font-semibold ${i === step ? 'border-primary text-primary' : 'border-border text-muted-foreground'}`}>
            {i + 1}. {label}
          </li>
        ))}
      </ol>

      {step === 0 ? (
        <section className="space-y-3" aria-label="Plano">
          <p className="text-muted-foreground">Contrato {proposal.contractNumber} · {proposal.partyName ?? 'Cliente'}. Os campos já vêm dos títulos lançados: confira.</p>
          {proposal.plans.length === 0 ? (
            <p role="alert" className="text-crit-ink">Nenhum plano cadastrado. Marque um item de Serviço como plano de assinatura no cadastro de itens.</p>
          ) : field('itemId', 'Plano', (
            <select value={d.itemId} onChange={(e) => set('itemId', e.target.value)} className={inputClass}>
              <option value="">Escolha o plano</option>
              {proposal.plans.map((p) => <option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}
            </select>
          ))}
          <div className="grid gap-3 sm:grid-cols-2">
            {field('monthlyAmount', 'Mensalidade', <MoneyInput value={d.monthlyAmount} onChange={(v) => set('monthlyAmount', v)} />)}
            {field('dueDay', 'Dia do vencimento', <input inputMode="numeric" value={d.dueDay} onChange={(e) => set('dueDay', e.target.value)} className={`${inputClass} tabular-nums`} />)}
            {field('startDate', 'Início da assinatura', <DateInput value={d.startDate} onChange={(v) => set('startDate', v)} />)}
            {field('fidelityMonths', 'Fidelidade (meses)', <input inputMode="numeric" value={d.fidelityMonths} onChange={(e) => set('fidelityMonths', e.target.value)} className={`${inputClass} tabular-nums`} />)}
          </div>
          <p className="text-xs text-muted-foreground">Reajuste pelo IPCA, multa de rescisão de 30% e aviso prévio de 30 dias, como no orçamento. Mudança depois, só por aditivo.</p>
          <div className="flex justify-end"><button type="button" onClick={() => setStep(1)} className="rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground">Ver títulos</button></div>
        </section>
      ) : null}

      {step === 1 ? (
        <section className="space-y-3" aria-label="Títulos">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <p className="inline-flex items-center text-muted-foreground">Marque cada título e confira a competência<Dica nome="Competência" texto={MIGRATION_DICAS.competencia} /></p>
            <button type="button" onClick={() => setD((x) => acceptSuggestions(x, proposal.titles))} className="rounded-md border border-border px-3 py-1.5 text-xs font-semibold">Marcar as sugestões</button>
          </div>
          {errors.links ? <p role="alert" className="text-xs text-crit-ink">{errors.links}</p> : null}
          <ul className="space-y-2" aria-label="Títulos do contrato e do cliente">
            {proposal.titles.map((t) => <TitleRow key={t.receivableId} title={t} draft={d} now={now} error={errors[`links.${t.receivableId}`]} onChange={setLink} />)}
          </ul>
          <div className="flex justify-between gap-2">
            <button type="button" onClick={() => setStep(0)} className="rounded-md px-3 py-2 font-semibold">Voltar</button>
            <button type="button" disabled={busy} onClick={() => void preview()} className="rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground disabled:opacity-60">Ver prévia</button>
          </div>
        </section>
      ) : null}

      {step >= 2 && plan ? <PlanView plan={plan} /> : null}
      {step === 2 && plan ? (
        <div className="flex justify-between gap-2">
          <button type="button" onClick={() => setStep(1)} className="rounded-md px-3 py-2 font-semibold">Voltar</button>
          <button type="button" onClick={() => setStep(3)} className="rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground">Continuar</button>
        </div>
      ) : null}
      {step === 2 && !plan ? (
        <div className="flex justify-end"><button type="button" disabled={busy} onClick={() => void preview()} className="rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground disabled:opacity-60">Ver prévia de novo</button></div>
      ) : null}
      {step === 3 && plan ? (
        <section className="space-y-3 rounded-md border border-border p-3" aria-label="Confirmar">
          <p className="font-semibold">{plan.summary}</p>
          <p className="text-xs text-muted-foreground">Nenhum título é cancelado ou alterado. O código da verificação em duas etapas pode ser pedido.</p>
          <div className="flex justify-between gap-2">
            <button type="button" onClick={() => setStep(2)} className="rounded-md px-3 py-2 font-semibold">Voltar</button>
            <button type="button" disabled={busy} onClick={() => void create()} className="rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground disabled:opacity-60">Criar assinatura</button>
          </div>
        </section>
      ) : null}

      {message ? <p role="alert" className="text-sm text-crit-ink">{message}</p> : null}
    </div>
  )
}

function TitleRow({ title: t, draft, now, error, onChange }: {
  title: MigrationTitle; draft: MigrationDraft; now: string; error?: string; onChange: (id: string, patch: Partial<MigrationDraft['links'][string]>) => void
}) {
  const link = draft.links[t.receivableId]
  return (
    <li className="space-y-2 rounded-md border border-border p-3">
      <div className="flex flex-wrap items-center gap-2">
        {link ? <input type="checkbox" aria-label={`Vincular ${t.number}`} checked={link.checked} onChange={(e) => onChange(t.receivableId, { checked: e.target.checked })} /> : null}
        <span className="font-semibold tabular-nums">{t.number}</span>
        <span className="text-muted-foreground">{RECEIVABLE_STATUS_LABEL[t.status] ?? t.status}{t.hasBillingSlip ? ' · com boleto' : ''}{t.fromContract ? '' : ' · sem contrato'}</span>
        <span className="ml-auto"><Money value={t.amount} className="font-semibold" /></span>
      </div>
      <p className="text-xs text-muted-foreground">{t.description}{t.dueDate ? ` · vence em ${formatDate(t.dueDate)}` : ''}</p>
      {t.blocker ? <p className="text-xs text-crit-ink">{t.blocker}</p> : null}
      {link?.checked ? (
        <div className="grid gap-2 sm:grid-cols-2">
          <label className="space-y-1 text-xs font-medium">
            <span>Competência</span>
            <input type="month" value={link.month} onChange={(e) => onChange(t.receivableId, { month: e.target.value })} className={`${inputClass} tabular-nums`} />
          </label>
          {isFutureOpen(t, now) ? (
            <label className="space-y-1 text-xs font-medium">
              <span className="inline-flex items-center">Este mês<Dica nome="Cobrar pelo título existente" texto={link.collectManually ? MIGRATION_DICAS.naoEnviar : MIGRATION_DICAS.cobrarExistente} /></span>
              <select value={link.collectManually ? 'manual' : 'existing'} onChange={(e) => onChange(t.receivableId, { collectManually: e.target.value === 'manual' })} className={inputClass}>
                <option value="existing">Manter e cobrar pelo título existente</option>
                <option value="manual">Manter e não enviar nada</option>
              </select>
            </label>
          ) : null}
        </div>
      ) : null}
      {link?.checked && t.suggestedCompetence && toMonth(t.suggestedCompetence) !== link.month ? <p className="text-xs text-warn-ink">Sugestão: {monthLabel(toMonth(t.suggestedCompetence))}.</p> : null}
      {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
    </li>
  )
}

function PlanView({ plan }: { plan: MigrationPlan }) {
  return (
    <section className="space-y-3" aria-label="Prévia">
      <p className="font-semibold">{plan.summary}</p>
      <div>
        <h3 className="text-xs font-semibold uppercase text-muted-foreground">Já lançadas: o ERP respeita</h3>
        <ul className="mt-1 space-y-1">
          {plan.covered.map((c) => (
            <li key={c.competence} className="flex flex-wrap gap-2 tabular-nums">
              <span className="font-semibold">{monthLabel(toMonth(c.competence))}</span>
              <span>{c.number}</span>
              <Money value={c.amount} />
              {c.collectManually ? <span className="text-muted-foreground">· sem envio (manual)</span> : null}
            </li>
          ))}
        </ul>
      </div>
      {plan.skipped.length > 0 ? (
        <div>
          <h3 className="text-xs font-semibold uppercase text-muted-foreground">Sem título e o ERP não vai gerar</h3>
          <p className="mt-1 tabular-nums">{plan.skipped.map((s) => monthLabel(toMonth(s))).join(', ')}</p>
          <p className="text-xs text-muted-foreground">Mês passado não vira título vencido sozinho. Se for cobrar, use "Gerar competência agora" em Cobranças de assinaturas.</p>
        </div>
      ) : null}
      <div>
        <h3 className="text-xs font-semibold uppercase text-muted-foreground">Próximas que o ERP vai gerar</h3>
        <p className="mt-1 tabular-nums">{plan.upcoming.map((u) => monthLabel(toMonth(u))).join(', ')} · <Money value={plan.monthlyAmount} /> no dia {plan.dueDay}</p>
      </div>
    </section>
  )
}
