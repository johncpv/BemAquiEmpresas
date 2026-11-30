import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import {
  approveSubscriptionChange, cancelSubscription, getListSubscriptionHistoryQueryKey, previewSubscriptionCancel, proposeSubscriptionChange, rejectSubscriptionChange,
  resumeSubscription, setSubscriptionOverdueRule, suspendSubscription, undoSubscriptionCancel, useListSubscriptionHistory, useListSubscriptionPlans,
} from '@/api/generated/bemaqui'
import type { ContractSubscriptionView, SubscriptionCancelPreview, SubscriptionChangeView, SubscriptionChargeInfo } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useHelp } from '@/help/help-context'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import {
  ACTION_LABEL, CHANGE_KIND_LABEL, LIFECYCLE_DICAS, REASON_MAX, competenceLabel, initialPlanChange, requestedOnMin, lifecycleActions, parseAmount, planChangeProblems, type PlanChangeDraft,
} from './subscription-lifecycle'

const todayIso = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' })

function errorText(e: unknown, fallback: string) {
  return e instanceof ApiError ? e.message : fallback
}

/** Rótulo do motivo livre (B5): até 200 caracteres e a Dica de não registrar dado pessoal. */
function ReasonLabel({ text }: { text: string }) {
  return <span className="inline-flex items-center">{text}<Dica nome="Motivo" texto={LIFECYCLE_DICAS.motivo} /></span>
}

/** Títulos em lista (próximo passo: abrir o título no Financeiro). */
function Charges({ items, title }: { items: SubscriptionChargeInfo[]; title: string }) {
  if (items.length === 0) return null
  return (
    <div className="space-y-1">
      <p className="text-xs font-semibold">{title}</p>
      <ul className="space-y-1 text-xs">
        {items.map((c) => (
          <li key={c.receivableId} className="flex flex-wrap gap-x-2">
            <Link to="/app/financeiro/receber/$id" params={{ id: c.receivableId }} className="font-semibold underline">{c.number}</Link>
            <span>{competenceLabel(c.competence)}</span>
            <Money value={c.balance} />
            {c.blocker ? <span className="text-warn-ink">{c.blocker}</span> : null}
          </li>
        ))}
      </ul>
    </div>
  )
}

/**
 * Ciclo de vida da assinatura no cartão (REC-01e): situação (suspensa, cancelada no aviso, sugestão por atraso), ações que cabem ("Trocar plano",
 * "Suspender", "Retomar", "Cancelar assinatura", "Desfazer cancelamento"), troca pendente, regra de atraso e histórico.
 */
export function SubscriptionLifecycle({ s, contractId, onChanged }: { s: ContractSubscriptionView; contractId: string; onChanged: () => Promise<void> }) {
  const can = { edit: useCan('subscriptions.edit'), approve: useCan('subscriptions.approve'), cancel: useCan('subscriptions.cancel') }
  const life = s.lifecycle
  const [done, setDone] = useState<{ text: string; charges?: SubscriptionChargeInfo[]; chargesTitle?: string }>()
  const [changing, setChanging] = useState(false)
  const [cancelling, setCancelling] = useState(false)
  const [showHistory, setShowHistory] = useState(false)
  const suspendKey = useIdempotencyKey()
  const resumeKey = useIdempotencyKey()
  const undoKey = useIdempotencyKey()
  const [suspendReason, setSuspendReason] = useState('')
  const queryClient = useQueryClient()
  if (!life) return null
  const actions = lifecycleActions(life, can)
  const refresh = async () => {
    await onChanged()
    await queryClient.invalidateQueries({ queryKey: getListSubscriptionHistoryQueryKey(contractId, s.id) })
  }

  return (
    <div className="space-y-3 border-t border-border pt-3">
      {s.status === 'Suspended' ? (
        <p className="rounded-md border-l-4 border-warn bg-warn-soft p-3">Suspensa desde {life.suspendedAt ? formatDate(life.suspendedAt) : '-'}: {life.suspendReason}. Nenhuma mensalidade nova é gerada.</p>
      ) : null}
      {s.status === 'Cancelled' && life.endsOn ? (
        <p className="rounded-md bg-muted p-3">
          Cancelada{life.cancelRequestedOn ? ` (pedido em ${formatDate(life.cancelRequestedOn)})` : ''}: cobra até {formatDate(life.endsOn)}.
          {life.feeAmount ? <> Multa de <Money value={life.feeAmount} />{life.feeWaived ? ' (reduzida)' : ''}.</> : ' Sem multa.'}
        </p>
      ) : null}
      {life.overdueDays ? (
        <p role="alert" className="rounded-md border-l-4 border-crit bg-crit-soft p-3">
          Mensalidade há {life.overdueDays} dias em atraso ({life.overdueCount} {life.overdueCount === 1 ? 'título' : 'títulos'}). O sistema sugere suspender; nada muda sem a sua decisão.
        </p>
      ) : null}
      {!life.autoRenew && life.endsOn && s.status === 'Active' ? <p className="text-muted-foreground">Prazo final em {formatDate(life.endsOn)}; depois disso a assinatura é encerrada.</p> : null}
      <dl className="grid gap-2 sm:grid-cols-3">
        <div><dt className="text-xs text-muted-foreground">Mensalidade vigente</dt><dd><Money value={life.currentAmount} className="font-semibold" /></dd></div>
        <div><dt className="flex items-center text-xs text-muted-foreground">Fidelidade até<Dica nome="Fidelidade" texto={LIFECYCLE_DICAS.fidelidade} /></dt><dd className="tabular-nums">{life.fidelityUntil ? formatDate(life.fidelityUntil) : 'Sem fidelidade'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Renovação</dt><dd>{life.autoRenew ? 'Automática' : `Até ${life.endsOn ? formatDate(life.endsOn) : '-'}`}</dd></div>
      </dl>

      {life.pendingChangeId ? <PendingChange contractId={contractId} s={s} onDone={async (text) => { setDone({ text }); await refresh() }} /> : null}

      {done ? (
        <div role="status" className="space-y-2 rounded-md border border-ok-soft bg-ok-soft p-3">
          <p className="font-semibold">{done.text}</p>
          {done.charges ? <Charges items={done.charges} title={done.chargesTitle ?? 'Títulos'} /> : null}
        </div>
      ) : null}

      {actions.length > 0 ? (
        <div className="flex flex-wrap gap-2 max-sm:flex-col">
          {actions.includes('changePlan') ? <button type="button" onClick={() => setChanging(true)} className="min-h-10 rounded-md border border-border px-3 py-2 font-semibold">{ACTION_LABEL.changePlan}</button> : null}
          {actions.includes('suspend') ? (
            <ConfirmDialog verb="Suspender" done="Suspensa" title={`Suspender ${s.planName}?`}
              description="Nenhuma mensalidade nova é gerada até a retomada, e os meses suspensos não são cobrados depois. Os títulos já gerados continuam em aberto."
              onOpen={() => setSuspendReason('')}
              preconditions={[{ ok: suspendReason.trim().length > 0, text: 'Informe o motivo da suspensão.' }]}
              trigger={<button type="button" className="min-h-10 rounded-md border border-border px-3 py-2 font-semibold">{ACTION_LABEL.suspend}</button>}
              onConfirm={async () => {
                const r = await suspendSubscription(contractId, s.id, { reason: suspendReason.trim(), version: s.version }, suspendKey.options)
                suspendKey.renew()
                setDone({ text: r.message, charges: r.openCharges, chargesTitle: 'Títulos já gerados em aberto (cancele pelo Financeiro se não for cobrar)' })
                await refresh()
              }}>
              <label className="block space-y-1 font-medium">
                <ReasonLabel text="Motivo" />
                <textarea value={suspendReason} onChange={(e) => setSuspendReason(e.target.value)} maxLength={REASON_MAX} rows={2} className={inputClass} />
              </label>
            </ConfirmDialog>
          ) : null}
          {actions.includes('resume') ? (
            <ConfirmDialog verb="Retomar" done="Retomada" title={`Retomar ${s.planName}?`}
              description="A cobrança volta a partir do próximo vencimento depois de hoje. Os meses suspensos não são cobrados."
              trigger={<button type="button" className="min-h-10 rounded-md bg-primary px-3 py-2 font-semibold text-primary-foreground">{ACTION_LABEL.resume}</button>}
              onConfirm={async () => {
                const r = await resumeSubscription(contractId, s.id, { version: s.version }, resumeKey.options)
                resumeKey.renew()
                setDone({ text: r.message })
                await refresh()
              }} />
          ) : null}
          {actions.includes('cancel') ? <button type="button" onClick={() => setCancelling(true)} className="min-h-10 rounded-md px-3 py-2 font-semibold text-crit-ink">{ACTION_LABEL.cancel}</button> : null}
          {actions.includes('undoCancel') ? (
            <ConfirmDialog verb="Desfazer cancelamento" done="Cancelamento desfeito" title="Desfazer o cancelamento?"
              description="A assinatura volta a cobrar normalmente e o título da multa (se houver e ainda sem baixa) é cancelado."
              trigger={<button type="button" className="min-h-10 rounded-md border border-border px-3 py-2 font-semibold">{ACTION_LABEL.undoCancel}</button>}
              onConfirm={async () => {
                const r = await undoSubscriptionCancel(contractId, s.id, { version: s.version }, undoKey.options)
                undoKey.renew()
                setDone({ text: r.message })
                await refresh()
              }} />
          ) : null}
        </div>
      ) : null}

      {can.edit && s.status === 'Active' ? <OverdueRule s={s} contractId={contractId} onChanged={refresh} /> : null}

      <button type="button" onClick={() => setShowHistory((v) => !v)} className="text-xs font-semibold underline" aria-expanded={showHistory}>
        {showHistory ? 'Esconder histórico' : 'Ver histórico da assinatura'}
      </button>
      {showHistory ? <History contractId={contractId} subscriptionId={s.id} /> : null}

      <PlanChangePanel open={changing} s={s} contractId={contractId} onClose={() => setChanging(false)}
        onDone={async (text) => { setChanging(false); setDone({ text }); await refresh() }} />
      <CancelPanel open={cancelling} s={s} contractId={contractId} onClose={() => setCancelling(false)}
        onDone={async (text, kept) => { setCancelling(false); setDone({ text, charges: kept, chargesTitle: 'Títulos com baixa que ficaram (fale com o financeiro)' }); await refresh() }} />
    </div>
  )
}

/** Regra "Sugerir suspensão por atraso" (CA 4): só avisa; nunca suspende sozinho. */
function OverdueRule({ s, contractId, onChanged }: { s: ContractSubscriptionView; contractId: string; onChanged: () => Promise<void> }) {
  const life = s.lifecycle!
  const [days, setDays] = useState(String(life.suspendAfterDays))
  const [message, setMessage] = useState<{ ok: boolean; text: string }>()
  const save = async (enabled: boolean) => {
    const n = Number(days)
    if (!Number.isInteger(n) || n < 5 || n > 90) { setMessage({ ok: false, text: 'Os dias de atraso vão de 5 a 90.' }); return }
    try {
      await setSubscriptionOverdueRule(contractId, s.id, { suspendOnOverdue: enabled, suspendAfterDays: n, version: s.version })
      setMessage({ ok: true, text: enabled ? 'Regra salva' : 'Regra desligada' })
      await onChanged()
    } catch (e) { setMessage({ ok: false, text: errorText(e, 'Não foi possível salvar a regra.') }) }
  }
  return (
    <div className="flex flex-wrap items-end gap-2">
      <label className="flex items-center gap-2 text-xs font-medium">
        <input type="checkbox" checked={life.suspendOnOverdue} onChange={(e) => void save(e.target.checked)} />
        <span className="inline-flex items-center">Sugerir suspensão por atraso<Dica nome="Suspensão por atraso" texto={LIFECYCLE_DICAS.atraso} /></span>
      </label>
      <label className="space-y-1 text-xs font-medium">
        <span>Dias de atraso</span>
        <input inputMode="numeric" value={days} onChange={(e) => setDays(e.target.value)} onBlur={() => { if (life.suspendOnOverdue && days !== String(life.suspendAfterDays)) void save(true) }}
          className={`${inputClass} w-20 tabular-nums`} />
      </label>
      {message ? <p role={message.ok ? 'status' : 'alert'} className={`w-full text-xs ${message.ok ? 'text-ok-ink' : 'text-crit-ink'}`}>{message.text}</p> : null}
    </div>
  )
}

/** Histórico append-only (troca, suspensão, cancelamento, multa dispensada...), com estados de carregando, vazio e erro. */
function History({ contractId, subscriptionId }: { contractId: string; subscriptionId: string }) {
  const query = useListSubscriptionHistory(contractId, subscriptionId)
  if (query.isPending) return <Skeleton className="h-16" />
  if (query.isError) return <ErrorState title="Não foi possível carregar o histórico." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  if (query.data.length === 0) return <p className="text-xs text-muted-foreground">Nenhuma alteração ainda. Troca de plano, suspensão e cancelamento aparecem aqui, com quem fez e o motivo.</p>
  return (
    <ul className="space-y-1 text-xs" aria-label="Histórico da assinatura">
      {query.data.map((c) => (
        <li key={c.id} className="flex flex-wrap gap-x-2">
          <span className="tabular-nums text-muted-foreground">{formatDate(c.createdAt)}</span>
          <span className="font-semibold">{CHANGE_KIND_LABEL[c.kind] ?? c.kind}</span>
          <span>{c.summary}</span>
          {c.reason ? <span className="text-muted-foreground">— {c.reason}</span> : null}
          {c.decidedByName ?? c.requestedByName ? <span className="text-muted-foreground">({c.decidedByName ?? c.requestedByName})</span> : null}
        </li>
      ))}
    </ul>
  )
}

/** Troca pendente: antes → depois, vigência se aprovada hoje e as ações (aprovar com 2FA; recusar com motivo). */
function PendingChange({ contractId, s, onDone }: { contractId: string; s: ContractSubscriptionView; onDone: (text: string) => Promise<void> }) {
  const query = useListSubscriptionHistory(contractId, s.id)
  const canApprove = useCan('subscriptions.approve')
  const canEdit = useCan('subscriptions.edit')
  const approveKey = useIdempotencyKey()
  const rejectKey = useIdempotencyKey()
  const [reason, setReason] = useState('')
  if (query.isPending) return <Skeleton className="h-16" />
  if (query.isError) return <ErrorState title="Não foi possível carregar a troca pendente." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  const c: SubscriptionChangeView | undefined = query.data.find((x) => x.status === 'Pending')
  if (!c) return null
  return (
    <div className="space-y-2 rounded-md border border-border border-l-4 border-l-warn bg-card p-3">
      <p className="font-semibold">{c.summary}</p>
      <p className="flex items-center">
        <span>{c.fromPlanName} <Money value={c.currentAmount ?? 0} /> → {c.toPlanName} <Money value={c.toAmount ?? 0} className="font-semibold" />
          {c.effectiveIfApprovedToday ? <> a partir de <strong>{competenceLabel(c.effectiveIfApprovedToday)}</strong></> : null}.</span>
        <Dica nome="Vigência" texto={LIFECYCLE_DICAS.vigencia} />
      </p>
      {c.chargeDifference ? <p className="text-xs">Diferença proporcional: {c.differenceIfApprovedToday ? <Money value={c.differenceIfApprovedToday} /> : 'nenhuma (sem aumento)'}</p> : null}
      <p className="text-xs text-muted-foreground">Proposta por {c.requestedByName ?? '-'}: {c.reason}</p>
      <div className="flex flex-wrap gap-2">
        {canApprove ? (
          <ConfirmDialog verb="Aprovar troca" done="Troca aprovada" size="lg" title="Aprovar a troca de plano?"
            description="Vira um aditivo do contrato. O plano novo vale a partir do mês indicado; os títulos já gerados não mudam e o reajuste aberto é dispensado."
            impact={<p>{c.fromPlanName} <Money value={c.currentAmount ?? 0} /> → {c.toPlanName} <Money value={c.toAmount ?? 0} /> a partir de {competenceLabel(c.effectiveIfApprovedToday)}</p>}
            preconditions={[{ ok: !!c.effectiveIfApprovedToday, text: 'Recarregue para ver o mês em que o plano novo começa.' }]}
            trigger={<button type="button" className="min-h-10 rounded-md bg-primary px-3 py-2 font-semibold text-primary-foreground">Aprovar troca</button>}
            onConfirm={async () => {
              if (!c.effectiveIfApprovedToday) return
              const r = await approveSubscriptionChange(contractId, c.id, { version: c.version, expectedEffectiveCompetence: c.effectiveIfApprovedToday }, approveKey.options)
              approveKey.renew()
              await onDone(r.message)
            }} />
        ) : <p className="text-xs text-muted-foreground">Esperando quem aprova Assinaturas.</p>}
        {canEdit || canApprove ? (
          <ConfirmDialog verb="Recusar troca" done="Troca recusada" title="Recusar a troca de plano?" description="A assinatura continua como está."
            onOpen={() => setReason('')} preconditions={[{ ok: reason.trim().length > 0, text: 'Informe o motivo.' }]}
            trigger={<button type="button" className="min-h-10 rounded-md border border-border px-3 py-2 font-semibold">Recusar</button>}
            onConfirm={async () => {
              const r = await rejectSubscriptionChange(contractId, c.id, { reason: reason.trim(), version: c.version }, rejectKey.options)
              rejectKey.renew()
              await onDone(r.message)
            }}>
            <label className="block space-y-1 font-medium"><ReasonLabel text="Motivo" />
              <textarea value={reason} onChange={(e) => setReason(e.target.value)} maxLength={REASON_MAX} rows={2} className={inputClass} /></label>
          </ConfirmDialog>
        ) : null}
      </div>
    </div>
  )
}

/** "Trocar plano" (CA 1): formulário que nasce com o plano e o valor vigentes; a aprovação é de outra permissão. */
function PlanChangePanel({ open, s, contractId, onClose, onDone }: { open: boolean; s: ContractSubscriptionView; contractId: string; onClose: () => void; onDone: (text: string) => Promise<void> }) {
  const { setTab } = useHelp()
  useEffect(() => {
    if (!open) return
    setTab('ciclo-de-vida')
    return () => setTab('assinatura')
  }, [open, setTab])
  return (
    <SidePanel open={open} onOpenChange={(o) => { if (!o) onClose() }} title={`Trocar plano de ${s.planName}`} description="Vira aditivo depois da aprovação. Títulos já gerados não mudam.">
      {open ? <PlanChangeForm s={s} contractId={contractId} onDone={onDone} /> : null}
    </SidePanel>
  )
}

function PlanChangeForm({ s, contractId, onDone }: { s: ContractSubscriptionView; contractId: string; onDone: (text: string) => Promise<void> }) {
  const life = s.lifecycle!
  const plans = useListSubscriptionPlans(contractId)
  const [d, setD] = useState<PlanChangeDraft>(() => initialPlanChange({ itemId: s.itemId, currentAmount: life.currentAmount, fidelityMonths: s.fidelityMonths, autoRenew: life.autoRenew, endsOn: life.endsOn }))
  const [touched, setTouched] = useState(false)
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const key = useIdempotencyKey()
  const problems = planChangeProblems(d, todayIso())
  const set = <K extends keyof PlanChangeDraft>(k: K, v: PlanChangeDraft[K]) => setD((x) => ({ ...x, [k]: v }))

  const submit = async () => {
    setTouched(true)
    if (problems.length > 0) return
    setBusy(true)
    setError(undefined)
    try {
      const r = await proposeSubscriptionChange(contractId, s.id, {
        itemId: d.itemId || null, monthlyAmount: parseAmount(d.monthlyAmount)!, fidelityMonths: Number(d.fidelityMonths), restartFidelity: d.restartFidelity,
        autoRenew: d.autoRenew, endsOn: d.autoRenew ? null : d.endsOn, chargeDifference: d.chargeDifference, reason: d.reason.trim(), version: s.version,
      }, key.options)
      key.renew()
      await onDone(r.message)
    } catch (e) { setError(errorText(e, 'Não foi possível propor a troca.')) } finally { setBusy(false) }
  }

  return (
    <div className="space-y-4 text-sm">
      <label className="block space-y-1 font-medium">
        <span>Plano</span>
        {plans.isError ? <span className="block text-xs text-crit-ink">Não foi possível carregar os planos. Mantenha o plano atual ou tente de novo.</span> : null}
        <select value={d.itemId} onChange={(e) => set('itemId', e.target.value)} className={inputClass} disabled={plans.isPending}>
          <option value={s.itemId ?? ''}>{s.planName} (atual)</option>
          {(plans.data ?? []).filter((p) => p.id !== s.itemId).map((p) => <option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}
        </select>
      </label>
      <label className="block space-y-1 font-medium">
        <span>Mensalidade nova (R$)</span>
        <input inputMode="decimal" value={d.monthlyAmount} onChange={(e) => set('monthlyAmount', e.target.value)} className={`${inputClass} tabular-nums`} />
        <span className="block text-xs text-muted-foreground">Hoje: <Money value={life.currentAmount} /></span>
      </label>
      <div className="grid gap-3 sm:grid-cols-2">
        <label className="block space-y-1 font-medium"><span>Fidelidade (meses)</span>
          <input inputMode="numeric" value={d.fidelityMonths} onChange={(e) => set('fidelityMonths', e.target.value)} className={`${inputClass} tabular-nums`} /></label>
        <label className="flex items-center gap-2 self-end font-medium">
          <input type="checkbox" checked={d.restartFidelity} onChange={(e) => set('restartFidelity', e.target.checked)} />
          <span className="inline-flex items-center">Reiniciar a fidelidade na vigência<Dica nome="Fidelidade" texto={LIFECYCLE_DICAS.fidelidade} /></span>
        </label>
      </div>
      <label className="flex items-center gap-2 font-medium">
        <input type="checkbox" checked={d.autoRenew} onChange={(e) => set('autoRenew', e.target.checked)} />
        <span>Renovação automática (sem prazo final)</span>
      </label>
      {!d.autoRenew ? (
        <label className="block space-y-1 font-medium"><span>Fim do prazo</span>
          <input type="date" value={d.endsOn} onChange={(e) => set('endsOn', e.target.value)} className={`${inputClass} tabular-nums`} /></label>
      ) : null}
      <label className="flex items-center gap-2 font-medium">
        <input type="checkbox" checked={d.chargeDifference} onChange={(e) => set('chargeDifference', e.target.checked)} />
        <span className="inline-flex items-center">Cobrar a diferença proporcional da competência já titulada<Dica nome="Diferença proporcional" texto={LIFECYCLE_DICAS.diferenca} /></span>
      </label>
      <label className="block space-y-1 font-medium"><ReasonLabel text="Motivo" />
        <textarea value={d.reason} onChange={(e) => set('reason', e.target.value)} maxLength={REASON_MAX} rows={2} className={inputClass} /></label>
      <p className="flex items-start rounded-md bg-info-soft p-3"><span>O plano novo vale a partir do primeiro mês sem título; a aprovação mostra o mês exato.</span><Dica nome="Vigência" texto={LIFECYCLE_DICAS.vigencia} /></p>
      {touched && problems.length > 0 ? <ul role="alert" className="list-disc pl-5 text-xs text-crit-ink">{problems.map((p) => <li key={p}>{p}</li>)}</ul> : null}
      {error ? <p role="alert" className="text-xs text-crit-ink">{error}</p> : null}
      <button type="button" disabled={busy} onClick={() => void submit()} className="min-h-10 w-full rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground disabled:opacity-60">
        {busy ? 'Enviando…' : 'Propor troca'}
      </button>
    </div>
  )
}

/** "Cancelar assinatura" (CA 5 a 7): prévia do servidor (fim, multa, títulos), digitação "CANCELAR" e dispensa da multa só para quem aprova. */
function CancelPanel({ open, s, contractId, onClose, onDone }: {
  open: boolean; s: ContractSubscriptionView; contractId: string; onClose: () => void; onDone: (text: string, kept: SubscriptionChargeInfo[]) => Promise<void>
}) {
  const [requestedOn, setRequestedOn] = useState(todayIso())
  const canApprove = useCan('subscriptions.approve')
  const [reason, setReason] = useState('')
  const [waive, setWaive] = useState(false)
  const [fee, setFee] = useState('')
  const [feeReason, setFeeReason] = useState('')
  const key = useIdempotencyKey()
  const { setTab } = useHelp()
  useEffect(() => {
    if (!open) return
    setTab('ciclo-de-vida')
    return () => setTab('assinatura')
  }, [open, setTab])
  // Prévia do servidor (CA 5): recalculada a cada data do pedido; nada é gravado.
  const previewQuery = useQuery({
    queryKey: ['subscription-cancel-preview', contractId, s.id, requestedOn],
    queryFn: () => previewSubscriptionCancel(contractId, s.id, { requestedOn }),
    enabled: open,
    retry: false,
    staleTime: 0,
  })
  const preview: SubscriptionCancelPreview | undefined = previewQuery.data
  const previewError = previewQuery.isError ? errorText(previewQuery.error, 'Não foi possível calcular a prévia.') : undefined

  const charged = waive ? parseAmount(fee) ?? (fee.trim() === '0' ? 0 : null) : preview?.fee ?? null
  return (
    <ConfirmDialog open={open} onOpenChange={(o) => { if (!o) onClose() }} verb="Cancelar assinatura" done="Cancelada" destructive size="lg" title={`Cancelar ${s.planName}?`}
      description="Confira a prévia: a última mensalidade cobrada, a multa e os títulos afetados."
      onOpen={() => { setReason(''); setWaive(false); setFee(''); setFeeReason(''); setRequestedOn(todayIso()) }}
      typed={{ word: 'CANCELAR', label: 'Digite CANCELAR para confirmar' }}
      preconditions={[
        { ok: !!preview, text: previewError ?? 'Calculando a prévia…' },
        { ok: reason.trim().length > 0, text: 'Informe o motivo do cancelamento.' },
        { ok: !preview?.requiresFinanceApproval, text: 'Cancela título vencido ou passa do limite de cancelamento: só quem aprova em Caixa e pagamentos confirma.' },
        { ok: preview?.hasRevenueAccount !== false, text: 'Falta a conta de receita das assinaturas (Financeiro → Cobranças de assinaturas).' },
        { ok: !waive || (charged !== null && feeReason.trim().length > 0), text: 'Para dispensar ou reduzir a multa, informe o valor cobrado e o motivo.' },
      ]}
      impactList={preview?.showsCharges ? {
        label: 'Títulos que serão cancelados',
        items: preview.toCancel.map((c) => ({ key: c.receivableId, primary: `${c.number} — ${competenceLabel(c.competence)}`, secondary: <Money value={c.balance} /> })),
        refused: preview.kept.map((c) => ({ key: c.receivableId, primary: `${c.number} — ${competenceLabel(c.competence)}`, reason: c.blocker ?? '' })),
      } : undefined}
      impact={preview ? (
        <div className="space-y-1 text-sm">
          <p>{preview.summary}</p>
          {!preview.showsCharges && preview.toCancelCount > 0 ? (
            <p>{preview.toCancelCount} {preview.toCancelCount === 1 ? 'título será cancelado' : 'títulos serão cancelados'} (<Money value={preview.toCancelTotal} />){preview.keptCount > 0 ? `; ${preview.keptCount} com baixa ${preview.keptCount === 1 ? 'fica' : 'ficam'}` : ''}.</p>
          ) : null}
          {preview.overdueCount > 0 ? (
            <p role="alert" className="rounded-md border-l-4 border-crit bg-crit-soft p-2">
              {preview.overdueCount} {preview.overdueCount === 1 ? 'título vencido será cancelado' : 'títulos vencidos serão cancelados'} (<Money value={preview.overdueTotal} />). Confira a data do pedido.
            </p>
          ) : null}
          <p className="flex items-center">Última mensalidade: <strong className="ml-1">{competenceLabel(preview.lastBilledCompetence)}</strong>; fim em {formatDate(preview.endsOn)}.<Dica nome="Aviso prévio" texto={LIFECYCLE_DICAS.avisoPrevio} /></p>
          <p className="flex items-center">Multa: {preview.fee > 0 ? <Money value={charged ?? preview.fee} className="ml-1 font-semibold" /> : <span className="ml-1">Sem multa</span>}
            {preview.fee > 0 ? <span className="ml-1 text-xs text-muted-foreground">(vence em {formatDate(preview.feeDueDate)})</span> : null}<Dica nome="Multa" texto={LIFECYCLE_DICAS.multa} /></p>
        </div>
      ) : previewError ? <p role="alert" className="text-crit-ink">{previewError}</p> : <Skeleton className="h-16" />}
      onConfirm={async () => {
        if (!preview) return
        const r = await cancelSubscription(contractId, s.id, {
          requestedOn, reason: reason.trim(), confirmation: 'CANCELAR', expectedFee: preview.fee, feeAmount: waive ? charged : null, feeReason: waive ? feeReason.trim() : null, version: s.version,
        }, key.options)
        key.renew()
        await onDone(r.message, r.kept)
      }}>
      <label className="block space-y-1 font-medium"><span>Data do pedido do cliente</span>
        <input type="date" value={requestedOn} min={requestedOnMin(todayIso(), canApprove)} max={todayIso()} onChange={(e) => setRequestedOn(e.target.value || todayIso())} className={`${inputClass} tabular-nums`} /></label>
      <label className="block space-y-1 font-medium"><ReasonLabel text="Motivo" />
        <textarea value={reason} onChange={(e) => setReason(e.target.value)} maxLength={REASON_MAX} rows={2} className={inputClass} /></label>
      {preview && preview.fee > 0 && preview.canWaiveFee ? (
        <div className="space-y-2 rounded-md border border-border p-3">
          <label className="flex items-center gap-2 font-medium"><input type="checkbox" checked={waive} onChange={(e) => setWaive(e.target.checked)} /><span>Dispensar ou reduzir a multa</span></label>
          {waive ? (
            <>
              <label className="block space-y-1 font-medium"><span>Multa cobrada (R$, 0 para dispensar)</span>
                <input inputMode="decimal" value={fee} onChange={(e) => setFee(e.target.value)} className={`${inputClass} tabular-nums`} /></label>
              <label className="block space-y-1 font-medium"><ReasonLabel text="Motivo da dispensa" />
                <textarea value={feeReason} onChange={(e) => setFeeReason(e.target.value)} maxLength={REASON_MAX} rows={2} className={inputClass} /></label>
            </>
          ) : null}
        </div>
      ) : null}
    </ConfirmDialog>
  )
}
