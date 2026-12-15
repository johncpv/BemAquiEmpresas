import { useGetContract, useGetProject } from '@/api/generated/bemaqui'
import type { BomConfigurationOffer, BomOrderHeader } from '@/api/generated/model'
import { useCan } from '@/pages/use-can'
import { soldDiffers, soldMemorial } from './memorial-bom'

/**
 * O memorial vendido do item desta OS (CA 12), lido do contrato: projeto → contrato → item do snapshot de mesma sequência. Só com projects.view; sem ele,
 * ou sem o item do projeto, não há comparação (a criação segue).
 */
export function useSoldMemorial(order: BomOrderHeader | undefined, offer: BomConfigurationOffer | null | undefined) {
  const canProjects = useCan('projects.view')
  const enabled = !!offer && canProjects && !!order?.projectItemId
  const project = useGetProject(order?.projectId ?? '', { query: { enabled } })
  const contractId = project.data?.contractId ?? ''
  const contract = useGetContract(contractId, { query: { enabled: enabled && !!contractId } })
  const sequence = project.data?.items.find((i) => i.id === order?.projectItemId)?.sequence
  const sold = enabled ? soldMemorial(contract.data?.snapshot, sequence) : null
  return { sold, message: offer ? soldDiffers(offer, sold) : null }
}
