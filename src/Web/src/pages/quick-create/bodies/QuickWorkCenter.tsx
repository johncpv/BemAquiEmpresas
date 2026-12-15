import { useGetSuggestedShifts } from '@/api/generated/bemaqui'
import { WorkCenterPanel } from '@/pages/production/WorkCenterPanel'
import type { QuickBodyProps } from '../types'
import { QuickPending } from './QuickPending'

/** Centro de trabalho no cadastro rápido (UX-02b): o painel da tela de Centros, com os turnos do último centro (propositivo). */
export default function QuickWorkCenter({ term, onCreated, onClose }: QuickBodyProps) {
  const suggested = useGetSuggestedShifts()
  if (suggested.isPending || suggested.isError) return <QuickPending title="Novo centro de trabalho" what="do centro de trabalho" failed={suggested.isError} onRetry={() => void suggested.refetch()} onClose={onClose} />
  return <WorkCenterPanel center={null} suggested={suggested.data} defaultName={term} onClose={onClose} onSaved={onClose}
    onCreated={(c) => void onCreated({ id: c.id, label: c.name, raw: c })} />
}
