import { UnitPanel } from '@/pages/inventory/UnitsPage'
import type { QuickBodyProps } from '../types'

/** Unidade no cadastro rápido (UX-02b): o próprio painel da tela de Unidades; o termo vira o nome (e a sigla, se já parecer uma). */
export default function QuickUnit({ term, onCreated, onClose }: QuickBodyProps) {
  return <UnitPanel unit={null} defaultName={term} onClose={onClose} onSaved={onClose}
    onCreated={(u) => void onCreated({ id: u.id, label: `${u.code} — ${u.name}`, raw: u })} />
}
