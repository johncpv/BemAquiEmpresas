import { useListSubscriptionAdjustments } from '@/api/generated/bemaqui'
import { useCan } from '@/pages/use-can'

/** Reajustes do contrato (REC-01d): uma consulta só para a seção da aba Assinatura e o alerta do topo do contrato. */
export function useContractAdjustments(contractId: string, enabled = true) {
  const canView = useCan('subscriptions.view')
  return useListSubscriptionAdjustments(contractId, { query: { enabled: canView && enabled } })
}
