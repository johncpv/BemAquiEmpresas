import { useListCostCenters } from '@/api/generated/bemaqui'
import { CostCenterPanel } from '@/pages/finance/CostCenterPanel'
import type { QuickBodyProps } from '../types'
import { QuickPending } from './QuickPending'

/** Centro de custo no cadastro rápido (UX-02b): o painel da tela de Centros de custo, com a lista para o centro pai e o código sugerido. */
export default function QuickCostCenter({ term, onCreated, onClose }: QuickBodyProps) {
  const all = useListCostCenters()
  if (all.isPending || all.isError) return <QuickPending title="Novo centro de custo" what="do centro de custo" failed={all.isError} onRetry={() => void all.refetch()} onClose={onClose} />
  return <CostCenterPanel center={null} parent={null} all={all.data} defaultName={term} onClose={onClose} onSaved={onClose}
    onCreated={(c) => void onCreated({ id: c.id, label: c.name, raw: c })} />
}
