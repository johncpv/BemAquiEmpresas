import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { generateSubscriptionCompetence, getListContractSubscriptionsQueryKey, undoSubscriptionMigration, useListContractSubscriptions } from '@/api/generated/bemaqui'
import type { ContractSubscriptionView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { ADJUSTMENTS, SUBSCRIPTION_DICAS, SUBSCRIPTION_STATUS } from '../quotes/subscriptions'
import { MIGRATION_DICAS, monthLabel, toMonth } from './subscription-migration'
import { SubscriptionAdjustments } from './SubscriptionAdjustments'
import { SubscriptionLifecycle } from './SubscriptionLifecycle'
import { adjustmentMonth } from './subscription-adjustments'
import { SubscriptionMigrationPanel } from './SubscriptionMigrationPanel'
import { SubscriptionUsage } from './SubscriptionUsage'
import { useCanMigrateSubscription } from './use-can-migrate'

/**
 * Aba "Assinatura" do contrato (REC-01a CA 10): a situação e a regra de início. REC-01c: "Transformar em assinatura" e a migrada. REC-01e: trocar plano,
 * suspender, retomar, cancelar com multa e o histórico, no cartão de cada assinatura. REC-01g: itens (quantidade × preço) e a quantidade por mês da assinatura por uso.
 */
export function ContractSubscriptionsTab({ contractId, active = false, external = false }: { contractId: string; active?: boolean; external?: boolean }) {
  const canView = useCan('subscriptions.view')
  const canMigrate = useCanMigrateSubscription()
  const [migrating, setMigrating] = useState(false)
  const [done, setDone] = useState<string>()
  const queryClient = useQueryClient()
  const query = useListContractSubscriptions(contractId, { query: { enabled: canView } })
  if (!canView) return <p className="text-sm text-muted-foreground">As condições e os valores da assinatura são restritos a quem vê Assinaturas.</p>
  if (query.isPending) return <Skeleton className="h-48" />
  if (query.isError) return <ErrorState title="Não foi possível carregar a assinatura." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  const refresh = () => queryClient.invalidateQueries({ queryKey: getListContractSubscriptionsQueryKey(contractId) })
  const live = query.data.some((s) => s.status !== 'Cancelled' && s.status !== 'Ended')
  const migrate = active && canMigrate && !live ? (
    <button type="button" onClick={() => setMigrating(true)} className="rounded-md bg-primary px-4 py-2 text-sm font-semibold text-primary-foreground">Transformar em assinatura</button>
  ) : null
  const panel = (
    <SubscriptionMigrationPanel contractId={contractId} open={migrating} onOpenChange={setMigrating}
      onDone={(r) => { setMigrating(false); setDone(r.plan.summary); void refresh() }} />
  )

  if (query.data.length === 0) {
    return (
      <>
        <EmptyState title="Este contrato não tem assinatura."
          description={migrate ? 'As mensalidades foram lançadas à mão? Transforme em assinatura: o ERP passa a cobrar sozinho, sem gerar de novo o que já foi lançado.' : 'Para vender um plano mensal, adicione o plano no orçamento antes de aprovar.'}
          action={migrate ?? undefined} />
        {panel}
      </>
    )
  }

  return (
    <div className="space-y-3">
      {done ? (
        <div role="status" className="space-y-2 rounded-md border border-ok-soft bg-ok-soft p-3 text-sm">
          <p className="font-semibold">Assinatura criada. {done}</p>
          <Link to="/app/financeiro/assinaturas" className="font-semibold underline">Ver cobranças da assinatura</Link>
        </div>
      ) : null}
      {migrate ? <div className="flex justify-end">{migrate}</div> : null}
      <SubscriptionAdjustments contractId={contractId} />
      <ul className="space-y-3" aria-label="Assinaturas do contrato">
        {query.data.map((s) => <SubscriptionCard key={s.id} s={s} contractId={contractId} onChanged={refresh} external={external} />)}
      </ul>
      {panel}
    </div>
  )
}

function SubscriptionCard({ s, contractId, onChanged, external }: { s: ContractSubscriptionView; contractId: string; onChanged: () => Promise<void>; external: boolean }) {
  const migrated = s.source === 'Migration'
  return (
    <li className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold">{s.planName}</span>
        <StatusChip tone={SUBSCRIPTION_STATUS[s.status]?.tone ?? 'neutral'}>{SUBSCRIPTION_STATUS[s.status]?.label ?? s.status}</StatusChip>
        <span className="text-muted-foreground">{s.startedOn ? `Começou em ${formatDate(s.startedOn)}` : s.startRule}</span>
      </div>
      {migrated && s.status !== 'Cancelled' ? (
        <p className="text-muted-foreground">
          Criada a partir dos títulos lançados à mão. {s.billingStartCompetence ? `O ERP cobra a partir de ${monthLabel(toMonth(s.billingStartCompetence))}.` : ''} As mensalidades deste contrato
          são cobradas pela assinatura: não lance parcelas de mensalidade à mão. <Link to="/app/financeiro/assinaturas" className="font-semibold underline">Ver cobranças</Link>
        </p>
      ) : null}
      <dl className="grid gap-2 sm:grid-cols-3">
        <div><dt className="text-xs text-muted-foreground">Mensalidade</dt><dd><Money value={s.monthlyAmount} className="font-semibold" />{s.adjustedAmount !== null && s.adjustedAmount !== undefined && s.adjustedFrom ? <span className="block text-xs text-muted-foreground">Reajustada: <Money value={s.adjustedAmount} /> a partir de {adjustmentMonth(s.adjustedFrom)}</span> : null}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Vencimento</dt><dd className="tabular-nums">Todo dia {s.dueDay}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Início</dt><dd>{s.startRule}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Fidelidade</dt><dd className="tabular-nums">{s.fidelityMonths === 0 ? 'Sem fidelidade' : `${s.fidelityMonths} meses`}</dd></div>
        <div><dt className="flex items-center text-xs text-muted-foreground">Carência<Dica nome="Carência" texto={SUBSCRIPTION_DICAS.carencia} /></dt><dd className="tabular-nums">{s.freeMonths === 0 ? 'Sem carência' : `${s.freeMonths} meses`}</dd></div>
        <div><dt className="flex items-center text-xs text-muted-foreground">1º mês<Dica nome="1º mês proporcional" texto={SUBSCRIPTION_DICAS.proporcional} /></dt><dd>{s.firstMonthMode === 'Full' ? 'Cheio' : 'Proporcional aos dias'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Reajuste anual</dt><dd>{s.adjustmentIndex === 'Fixed' ? `${s.adjustmentFixedPct ?? 0}% fixo` : ADJUSTMENTS.find((a) => a.value === s.adjustmentIndex)?.label}</dd></div>
        <div><dt className="flex items-center text-xs text-muted-foreground">Multa de rescisão<Dica nome="Multa de rescisão" texto={SUBSCRIPTION_DICAS.multa} /></dt><dd className="tabular-nums">{s.earlyCancelFeePct ? `${s.earlyCancelFeePct}%` : 'Sem multa'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Aviso prévio</dt><dd className="tabular-nums">{s.noticeDays} dias</dd></div>
      </dl>
      <SubscriptionUsage contractId={contractId} subscriptionId={s.id} onChanged={onChanged} />
      {migrated && s.status === 'Active' ? <MigratedActions s={s} contractId={contractId} onChanged={onChanged} /> : null}
      {external ? <p className="mt-2 text-sm text-muted-foreground">Esta assinatura vem de um aplicativo parceiro: suspender, cancelar e trocar de plano são feitos no aplicativo.</p> : <SubscriptionLifecycle s={s} contractId={contractId} onChanged={onChanged} />}
    </li>
  )
}

/** Próximo passo da migrada (REC-01c CA 8): "Gerar competência agora" (finance.edit) e "Desfazer migração" (subscriptions.approve, antes da 1ª cobrança). */
function MigratedActions({ s, contractId, onChanged }: { s: ContractSubscriptionView; contractId: string; onChanged: () => Promise<void> }) {
  const canGenerate = useCan('finance.edit')
  const canUndo = useCan('subscriptions.approve')
  const [month, setMonth] = useState('')
  const [message, setMessage] = useState<{ ok: boolean; text: string }>()
  const generateKey = useIdempotencyKey()
  const undoKey = useIdempotencyKey()

  const generate = async () => {
    if (!month) { setMessage({ ok: false, text: 'Escolha o mês.' }); return }
    try {
      const r = await generateSubscriptionCompetence({ subscriptionId: s.id, competence: `${month}-01` }, generateKey.options)
      generateKey.renew()
      setMessage({ ok: true, text: r.message })
    } catch (e) { setMessage({ ok: false, text: e instanceof ApiError ? e.message : 'Não foi possível gerar a competência.' }) }
  }

  return (
    <div className="flex flex-wrap items-end gap-2 border-t border-border pt-3">
      {canGenerate ? (
        <>
          <label className="space-y-1 text-xs font-medium">
            <span className="inline-flex items-center">Competência<Dica nome="Competência" texto={MIGRATION_DICAS.competencia} /></span>
            <input type="month" value={month} onChange={(e) => setMonth(e.target.value)} className={`${inputClass} tabular-nums`} />
          </label>
          <button type="button" onClick={() => void generate()} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Gerar competência agora</button>
        </>
      ) : null}
      {canUndo ? (
        <ConfirmDialog verb="Desfazer migração" done="Migração desfeita" destructive title="Desfazer a migração?"
          description="A assinatura é cancelada e os títulos lançados à mão ficam exatamente como estão. Só vale antes de o ERP gerar a primeira cobrança."
          trigger={<button type="button" className="ml-auto rounded-md px-3 py-2 text-sm font-semibold text-crit-ink">Desfazer migração</button>}
          onConfirm={async () => {
            await undoSubscriptionMigration(contractId, s.id, undoKey.options)
            undoKey.renew()
            await onChanged()
          }} />
      ) : null}
      {message ? <p role={message.ok ? 'status' : 'alert'} className={`w-full text-xs ${message.ok ? 'text-ok-ink' : 'text-crit-ink'}`}>{message.text}</p> : null}
    </div>
  )
}
