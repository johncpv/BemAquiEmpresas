import { useGetPositionsSummary } from '@/api/generated/bemaqui'
import { PositionPanel } from '@/pages/hr/PositionPanel'
import type { QuickBodyProps } from '../types'

/**
 * Cargo no cadastro rápido (UX-02b): o painel da tela de Cargos. Os encargos (para a prévia do custo-hora) carregam junto, como lá; sem
 * eles, a prévia usa 0%, também como lá. Ao salvar, o cargo novo fica escolhido e o painel fecha (a faixa salarial fica para a tela de Cargos).
 */
export default function QuickPosition({ term, onCreated, onClose }: QuickBodyProps) {
  const summary = useGetPositionsSummary()
  return <PositionPanel position={null} chargesPct={summary.data?.chargesPct ?? 0} defaultName={term} onClose={onClose} onSaved={onClose}
    onCreated={(p) => void onCreated({ id: p.id, label: p.name, raw: p })} />
}
