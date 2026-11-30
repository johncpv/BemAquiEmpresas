import { LocationPanel } from '@/pages/inventory/LocationPanel'
import type { QuickBodyProps } from '../types'

/** Local de estoque no cadastro rápido (UX-02b): o painel da tela de Locais; o termo vira o nome. */
export default function QuickLocation({ term, onCreated, onClose }: QuickBodyProps) {
  return <LocationPanel location={null} defaultName={term} onClose={onClose} onSaved={onClose}
    onCreated={(l) => void onCreated({ id: l.id, label: `${l.code} — ${l.name}`, raw: l })} />
}
