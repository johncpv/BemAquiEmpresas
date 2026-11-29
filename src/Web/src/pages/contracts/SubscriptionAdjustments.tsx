import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import {
  confirmSubscriptionAdjustment, dismissSubscriptionAdjustment, getListSubscriptionAdjustmentsQueryKey, resendSubscriptionAdjustmentNotice, useListSubscriptionAdjustments,
} from '@/api/generated/bemaqui'
import type { SubscriptionAdjustmentView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { Money } from '@/components/ui/money'
import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip, type StatusTone } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useHelp } from '@/help/help-context'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { ADJUSTMENT_DICAS, INDEX_LABEL, adjustmentDraftState, adjustmentMonth, initialAdjustmentDraft, isOpen, type AdjustmentDraft } from './subscription-adjustments'

const STATUS: Record<string, { label: string; tone: StatusTone }> = {
  Pending: { label: 'Aguardando confirmação', tone: 'warn' },
  Overdue: { label: 'Vencido', tone: 'crit' },
  Confirmed: { label: 'Confirmado', tone: 'ok' },
  Dismissed: { label: 'Dispensado', tone: 'neutral' },
}

/** Reajustes do contrato (REC-01d): uma consulta só para a seção da aba e o alerta do topo. */
export function useContractAdjustments(contractId: string, enabled = true) {
  const canView = useCan('subscriptions.view')
  return useListSubscriptionAdjustments(contractId, { query: { enabled: canView && enabled } })
}

/** Alerta no topo do contrato (CA 10): reajuste que passou do aniversário sem confirmação. Nada muda de valor sozinho. */
export function OverdueAdjustmentsBanner({ contractId }: { contractId: string }) {
  const query = useContractAdjustments(contractId)
  const overdue = (query.data ?? []).filter((a) => a.status === 'Overdue')
  if (overdue.length === 0) return null
  return (
    <div role="alert" className="rounded-md border-l-4 border-crit bg-crit-soft p-3 text-sm">
      {overdue.map((a) => <p key={a.id}><span className="font-semibold">Reajuste de {a.planName} passou do aniversário ({formatDate(a.anniversary)}) sem confirmação.</span> O valor não muda sem a sua decisão: abra a aba Assinatura para confirmar ou dispensar.</p>)}
    </div>
  )
}

/** Seção "Reajustes" da aba Assinatura (REC-01d): propostas abertas em destaque, com o próximo passo, e o histórico com o aviso ao cliente. */
export function SubscriptionAdjustments({ contractId }: { contractId: string }) {
  const query = useContractAdjustments(contractId)
  const queryClient = useQueryClient()
  const canApprove = useCan('subscriptions.approve')
  const [selected, setSelected] = useState<SubscriptionAdjustmentView>()
  const [done, setDone] = useState<string>()
  const refresh = () => queryClient.invalidateQueries({ queryKey: getListSubscriptionAdjustmentsQueryKey(contractId) })

  if (query.isPending) return <Skeleton className="h-24" />
  if (query.isError) return <ErrorState title="Não foi possível carregar os reajustes." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  const open = query.data.filter(isOpen)
  const history = query.data.filter((a) => !isOpen(a))

  return (
    <section className="space-y-3" aria-label="Reajustes">
      <h3 className="flex items-center text-sm font-semibold">Reajustes<Dica nome="Aniversário" texto={ADJUSTMENT_DICAS.aniversario} /></h3>
      {done ? <p role="status" className="rounded-md border border-ok-soft bg-ok-soft p-3 text-sm font-semibold">{done}</p> : null}
      {open.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum reajuste pendente. A proposta aparece aqui 30 dias antes do aniversário do contrato.</p> : null}
      {open.map((a) => (
        <div key={a.id} className={`space-y-2 rounded-md border border-border bg-card p-4 text-sm ${a.status === 'Overdue' ? 'border-l-4 border-l-crit' : 'border-l-4 border-l-warn'}`}>
          <div className="flex flex-wrap items-center gap-2">
            <StatusChip tone={STATUS[a.status]?.tone ?? 'neutral'}>{STATUS[a.status]?.label ?? a.status}</StatusChip>
            <span className="text-muted-foreground">Aniversário em {formatDate(a.anniversary)}</span>
          </div>
          <p className="font-semibold">{a.summary}</p>
          {a.computedPct === null || a.computedPct === undefined ? <p className="text-warn-ink">O Banco Central não respondeu: informe o percentual.</p> : null}
          {canApprove ? (
            <div className="flex flex-col gap-2 sm:flex-row">
              <button type="button" onClick={() => { setDone(undefined); setSelected(a) }} className="min-h-12 rounded-md bg-primary px-4 py-2 text-sm font-semibold text-primary-foreground">Confirmar reajuste</button>
            </div>
          ) : <p className="text-xs text-muted-foreground">Quem aprova Assinaturas confirma ou dispensa o reajuste.</p>}
        </div>
      ))}
      {history.length > 0 ? (
        <ul className="space-y-2" aria-label="Histórico de reajustes">
          {history.map((a) => <HistoryRow key={a.id} a={a} contractId={contractId} canApprove={canApprove} onChanged={refresh} />)}
        </ul>
      ) : null}
      <AdjustmentPanel contractId={contractId} adjustment={selected} onClose={() => setSelected(undefined)}
        onDone={(message) => { setSelected(undefined); setDone(message); void refresh() }} />
    </section>
  )
}

function HistoryRow({ a, contractId, canApprove, onChanged }: { a: SubscriptionAdjustmentView; contractId: string; canApprove: boolean; onChanged: () => Promise<void> }) {
  const key = useIdempotencyKey()
  const [message, setMessage] = useState<{ ok: boolean; text: string }>()
  const resend = async () => {
    try {
      const r = await resendSubscriptionAdjustmentNotice(contractId, a.id, key.options)
      key.renew()
      setMessage({ ok: true, text: r.message })
      await onChanged()
    } catch (e) { setMessage({ ok: false, text: e instanceof ApiError ? e.message : 'Não foi possível reenviar o aviso.' }) }
  }
  return (
    <li className="space-y-1 rounded-md border border-border p-3 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <StatusChip tone={STATUS[a.status]?.tone ?? 'neutral'}>{STATUS[a.status]?.label ?? a.status}</StatusChip>
        <span>{a.summary}</span>
      </div>
      {a.reason ? <p className="text-xs text-muted-foreground">Motivo: {a.reason}</p> : null}
      {a.status === 'Confirmed' ? (
        a.noticeError ? (
          <p className="flex flex-wrap items-center gap-2 text-xs text-crit-ink">Aviso não enviado: {a.noticeError}
            {canApprove ? <button type="button" onClick={() => void resend()} className="font-semibold underline">Reenviar</button> : null}
          </p>
        ) : <p className="text-xs text-muted-foreground">{a.notifiedAt ? 'Aviso enviado ao cliente.' : 'Aviso na fila.'}{a.decidedByName ? ` Confirmado por ${a.decidedByName}.` : ''}</p>
      ) : null}
      {message ? <p role={message.ok ? 'status' : 'alert'} className={`text-xs ${message.ok ? 'text-ok-ink' : 'text-crit-ink'}`}>{message.text}</p> : null}
    </li>
  )
}

/** Confirmar ou dispensar (CA 4, 6 e 8): o cálculo à vista, o percentual editável com motivo, a trava digitada e a vigência antes de confirmar. */
function AdjustmentPanel({ contractId, adjustment, onClose, onDone }: { contractId: string; adjustment?: SubscriptionAdjustmentView; onClose: () => void; onDone: (message: string) => void }) {
  const { setTab } = useHelp()
  useEffect(() => {
    if (!adjustment) return
    setTab('reajuste')
    return () => setTab('assinatura')
  }, [adjustment, setTab])
  return (
    <SidePanel open={!!adjustment} onOpenChange={(o) => { if (!o) onClose() }} title={adjustment ? `Reajuste de ${adjustment.planName}` : 'Reajuste'}
      description="Nada muda de valor sem a sua confirmação. O cliente é avisado por e-mail.">
      {adjustment ? <AdjustmentForm key={adjustment.id} contractId={contractId} a={adjustment} onDone={onDone} /> : null}
    </SidePanel>
  )
}

function AdjustmentForm({ contractId, a, onDone }: { contractId: string; a: SubscriptionAdjustmentView; onDone: (message: string) => void }) {
  const [d, setD] = useState<AdjustmentDraft>(() => initialAdjustmentDraft(a))
  const [dismissReason, setDismissReason] = useState('')
  const [touched, setTouched] = useState(false)
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const confirmKey = useIdempotencyKey()
  const dismissKey = useIdempotencyKey()
  const state = adjustmentDraftState(a, d)
  const set = (k: keyof AdjustmentDraft, v: string) => setD((x) => ({ ...x, [k]: v }))

  const confirm = async () => {
    setTouched(true)
    if (Object.keys(state.errors).length > 0 || state.pct === null) return
    setBusy(true)
    setError(undefined)
    try {
      const r = await confirmSubscriptionAdjustment(contractId, a.id, { appliedPct: state.pct, reason: d.reason.trim() || null, confirmation: d.typed.trim() || null, version: a.version }, confirmKey.options)
      confirmKey.renew()
      onDone(r.message)
    } catch (e) { setError(e instanceof ApiError ? e.message : 'Não foi possível confirmar o reajuste.') } finally { setBusy(false) }
  }

  const dismiss = async () => {
    if (!dismissReason.trim()) { setError('Informe o motivo para dispensar o reajuste deste ano.'); return }
    setBusy(true)
    setError(undefined)
    try {
      const r = await dismissSubscriptionAdjustment(contractId, a.id, { reason: dismissReason.trim(), version: a.version }, dismissKey.options)
      dismissKey.renew()
      onDone(r.message)
    } catch (e) { setError(e instanceof ApiError ? e.message : 'Não foi possível dispensar o reajuste.') } finally { setBusy(false) }
  }

  const show = (k: string) => (touched ? state.errors[k] : undefined)
  return (
    <div className="space-y-4 text-sm">
      <dl className="grid gap-3 sm:grid-cols-2">
        <div><dt className="flex items-center text-xs text-muted-foreground">Índice<Dica nome="Índice" texto={ADJUSTMENT_DICAS.indice} /></dt>
          <dd>{INDEX_LABEL[a.index] ?? a.index}{a.indexFrom && a.indexTo ? <span className="block text-xs text-muted-foreground">{adjustmentMonth(a.indexFrom)} a {adjustmentMonth(a.indexTo)}</span> : null}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Acumulado</dt><dd className="tabular-nums">{a.computedPct === null || a.computedPct === undefined ? 'A informar' : `${a.computedPct.toFixed(2).replace('.', ',')}%`}{a.noDeflation ? <span className="block text-xs text-muted-foreground">Sem deflação: índice negativo vira 0%</span> : null}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Mensalidade atual</dt><dd><Money value={a.oldAmount} /></dd></div>
        <div><dt className="text-xs text-muted-foreground">Novo valor</dt><dd>{state.preview === null ? '—' : <Money value={state.preview} className="font-semibold" />}</dd></div>
      </dl>
      {a.computedPct === null || a.computedPct === undefined ? <p className="rounded-md bg-warn-soft p-3">O Banco Central não respondeu: informe o percentual e o motivo.</p> : null}
      <label className="block space-y-1 font-medium">
        <span>Percentual do reajuste (%)</span>
        <input inputMode="decimal" value={d.pct} onChange={(e) => set('pct', e.target.value)} className={`${inputClass} tabular-nums`} aria-invalid={!!show('pct')} />
        {show('pct') ? <span className="block text-xs text-crit-ink">{show('pct')}</span> : null}
      </label>
      {state.needsReason ? (
        <label className="block space-y-1 font-medium">
          <span>Motivo</span>
          <textarea value={d.reason} onChange={(e) => set('reason', e.target.value)} maxLength={500} rows={2} className={inputClass} aria-invalid={!!show('reason')} />
          {show('reason') ? <span className="block text-xs text-crit-ink">{show('reason')}</span> : null}
        </label>
      ) : null}
      {state.needsTyped ? (
        <label className="block space-y-1 font-medium">
          <span>Percentual fora do comum. Digite CONFIRMAR</span>
          <input value={d.typed} onChange={(e) => set('typed', e.target.value)} className={inputClass} autoComplete="off" aria-invalid={!!show('typed')} />
          {show('typed') ? <span className="block text-xs text-crit-ink">{show('typed')}</span> : null}
        </label>
      ) : null}
      {a.effectiveIfConfirmedToday ? (
        <p className="flex items-start rounded-md bg-info-soft p-3">
          <span>Confirmando hoje, vale a partir da mensalidade de <strong>{adjustmentMonth(a.effectiveIfConfirmedToday)}</strong>.
            {a.confirmBy ? ` Confirme até ${formatDate(a.confirmBy)} para valer nesse mês; depois disso, passa para o mês seguinte.` : ''}</span>
          <Dica nome="Vigência" texto={ADJUSTMENT_DICAS.vigencia} />
        </p>
      ) : null}
      {error ? <p role="alert" className="text-crit-ink">{error}</p> : null}
      <button type="button" disabled={busy} onClick={() => void confirm()} className="min-h-12 w-full rounded-md bg-primary px-4 py-2 font-semibold text-primary-foreground disabled:opacity-60">Confirmar reajuste</button>
      <div className="space-y-2 border-t border-border pt-4">
        <label className="block space-y-1 font-medium">
          <span>Motivo para dispensar</span>
          <textarea value={dismissReason} onChange={(e) => setDismissReason(e.target.value)} maxLength={500} rows={2} className={inputClass} />
        </label>
        <button type="button" disabled={busy} onClick={() => void dismiss()} className="min-h-12 w-full rounded-md border border-border px-4 py-2 font-semibold disabled:opacity-60">Dispensar este ano</button>
      </div>
    </div>
  )
}
