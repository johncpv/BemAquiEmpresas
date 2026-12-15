import { useHasProfile, useNavigation } from '@/navigation/navigation-context'
import { useCan } from '@/pages/use-can'

/**
 * Quem pode "Transformar em assinatura" (REC-01c CA 1 e 7): aprova Assinaturas e vê o Financeiro, no tenant de serviços ou com Assinaturas já em uso
 * (a fábrica sem assinatura não ganha a aba).
 */
export function useCanMigrateSubscription() {
  const canApprove = useCan('subscriptions.approve')
  const canFinance = useCan('finance.view')
  const services = useHasProfile(['services'])
  const { all } = useNavigation()
  const inUse = all.some((m) => m.code === 'subscriptions' && !m.setupPending)
  return canApprove && canFinance && (services || inUse)
}
