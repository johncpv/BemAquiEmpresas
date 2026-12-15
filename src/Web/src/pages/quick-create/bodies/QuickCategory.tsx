import { useListItemCategories } from '@/api/generated/bemaqui'
import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { CategoryPanel } from '@/pages/inventory/CategoryPanel'
import type { QuickBodyProps } from '../types'

/**
 * Categoria de item no cadastro rápido (UX-02a): o próprio painel da tela de categorias (já é um SidePanel), com a lista para a
 * categoria pai. É o molde dos cadastros que já têm painel (UX-02b: unidade, conta, centro de custo, conta bancária, cargo, local...).
 */
export default function QuickCategory({ term, onCreated, onClose }: QuickBodyProps) {
  const all = useListItemCategories()
  if (all.isPending || all.isError) {
    return (
      <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title="Nova categoria">
        {all.isPending ? <Skeleton className="h-40" /> : <ErrorState title="Não foi possível abrir o cadastro da categoria." onRetry={() => void all.refetch()} />}
      </SidePanel>
    )
  }
  return (
    <CategoryPanel category={null} all={all.data} defaultName={term} onClose={onClose}
      onSaved={(c) => { if (c) void onCreated({ id: c.id, label: c.name, raw: c }) }} />
  )
}
