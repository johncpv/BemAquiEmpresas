import { Link } from '@tanstack/react-router'
import { useGetSubscriptionBillingSummary } from '@/api/generated/bemaqui'
import { useNavigation } from '@/navigation/navigation-context'

/**
 * Alerta do Financeiro (REC-01b CA 8): "N assinaturas sem boleto" depois das tentativas automáticas ou, com a cobrança automática desligada, enquanto
 * ninguém usa o "Emitir boleto", com o atalho para a lista. Só consulta com o módulo
 * de assinaturas liberado e configurado (a fábrica sem plano mensal não chama a rota).
 */
export function SubscriptionBillingAlert() {
  const { all } = useNavigation()
  const subscriptions = all.find((m) => m.code === 'subscriptions')
  const enabled = !!subscriptions && !subscriptions.locked && !subscriptions.setupPending
  const summary = useGetSubscriptionBillingSummary({ query: { enabled } })
  const count = enabled ? (summary.data?.exhausted ?? 0) + (summary.data?.awaitingManual ?? 0) : 0
  if (count === 0) return null
  return (
    <section role="status" className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">
      <span>{count === 1 ? '1 assinatura sem boleto' : `${count} assinaturas sem boleto`}: o título está salvo, mas o cliente ainda não recebeu a cobrança.</span>
      <Link to="/app/financeiro/assinaturas" className="rounded-md border border-border bg-card px-2.5 py-1 font-semibold text-foreground">Ver cobranças</Link>
    </section>
  )
}
