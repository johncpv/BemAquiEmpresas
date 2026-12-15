import { useListWarrantyDefaults } from '@/api/generated/bemaqui'
import { QuickFormPanel } from '@/components/form/quick-create'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { NewItemForm } from '@/pages/inventory/NewItemPage'
import type { QuickBodyProps } from '../types'

/** Item no cadastro rápido (UX-02a): o mesmo formulário do Novo item; a garantia padrão carrega antes, como na página (CA 12). */
export default function QuickItem({ term, onCreated, onClose }: QuickBodyProps) {
  const warranties = useListWarrantyDefaults()
  return (
    <QuickFormPanel title="Novo item" description="Comece pelo tipo. O formulário de trás continua como estava." saveLabel="Salvar item" onClose={onClose}>
      {(embedded) => (warranties.isPending ? <Skeleton className="h-64" />
        : warranties.isError ? <ErrorState title="Não foi possível abrir o cadastro do item." onRetry={() => void warranties.refetch()} />
          : <NewItemForm embedded={embedded} suggestedName={term} onCreated={(i) => onCreated({ id: i.id, label: `${i.code} — ${i.name}`, hint: i.unitCode, raw: i })} />)}
    </QuickFormPanel>
  )
}
