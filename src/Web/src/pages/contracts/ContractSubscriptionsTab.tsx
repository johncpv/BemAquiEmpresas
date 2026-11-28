import { useListContractSubscriptions } from '@/api/generated/bemaqui'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { ADJUSTMENTS, SUBSCRIPTION_DICAS, SUBSCRIPTION_STATUS } from '../quotes/subscriptions'

/** Aba "Assinatura" do contrato (REC-01a CA 10): só leitura, com a situação e a regra de início ("Começa quando o projeto for aceito"). */
export function ContractSubscriptionsTab({ contractId }: { contractId: string }) {
  const canView = useCan('subscriptions.view')
  const query = useListContractSubscriptions(contractId, { query: { enabled: canView } })
  if (!canView) return <p className="text-sm text-muted-foreground">As condições e os valores da assinatura são restritos a quem vê Assinaturas.</p>
  if (query.isPending) return <Skeleton className="h-48" />
  if (query.isError) return <ErrorState title="Não foi possível carregar a assinatura." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
  if (query.data.length === 0) return <EmptyState title="Este contrato não tem assinatura." description="Para vender um plano mensal, adicione o plano no orçamento antes de aprovar." />
  return (
    <ul className="space-y-3" aria-label="Assinaturas do contrato">
      {query.data.map((s) => (
        <li key={s.id} className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            <span className="font-semibold">{s.planName}</span>
            <StatusChip tone={SUBSCRIPTION_STATUS[s.status]?.tone ?? 'neutral'}>{SUBSCRIPTION_STATUS[s.status]?.label ?? s.status}</StatusChip>
            <span className="text-muted-foreground">{s.startedOn ? `Começou em ${formatDate(s.startedOn)}` : s.startRule}</span>
          </div>
          <dl className="grid gap-2 sm:grid-cols-3">
            <div><dt className="text-xs text-muted-foreground">Mensalidade</dt><dd><Money value={s.monthlyAmount} className="font-semibold" /></dd></div>
            <div><dt className="text-xs text-muted-foreground">Vencimento</dt><dd className="tabular-nums">Todo dia {s.dueDay}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Início</dt><dd>{s.startRule}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Fidelidade</dt><dd className="tabular-nums">{s.fidelityMonths === 0 ? 'Sem fidelidade' : `${s.fidelityMonths} meses`}</dd></div>
            <div><dt className="flex items-center text-xs text-muted-foreground">Carência<Dica nome="Carência" texto={SUBSCRIPTION_DICAS.carencia} /></dt><dd className="tabular-nums">{s.freeMonths === 0 ? 'Sem carência' : `${s.freeMonths} meses`}</dd></div>
            <div><dt className="flex items-center text-xs text-muted-foreground">1º mês<Dica nome="1º mês proporcional" texto={SUBSCRIPTION_DICAS.proporcional} /></dt><dd>{s.firstMonthMode === 'Full' ? 'Cheio' : 'Proporcional aos dias'}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Reajuste anual</dt><dd>{s.adjustmentIndex === 'Fixed' ? `${s.adjustmentFixedPct ?? 0}% fixo` : ADJUSTMENTS.find((a) => a.value === s.adjustmentIndex)?.label}</dd></div>
            <div><dt className="flex items-center text-xs text-muted-foreground">Multa de rescisão<Dica nome="Multa de rescisão" texto={SUBSCRIPTION_DICAS.multa} /></dt><dd className="tabular-nums">{s.earlyCancelFeePct ? `${s.earlyCancelFeePct}%` : 'Sem multa'}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Aviso prévio</dt><dd className="tabular-nums">{s.noticeDays} dias</dd></div>
          </dl>
        </li>
      ))}
    </ul>
  )
}
