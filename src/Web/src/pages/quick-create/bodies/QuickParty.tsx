import { QuickFormPanel } from '@/components/form/quick-create'
import { NewPartyForm } from '@/pages/parties/NewPartyPage'
import type { QuickBodyProps } from '../types'

/** Cliente ou fornecedor no cadastro rápido (UX-02a): o mesmo formulário do Novo terceiro, com o papel da tela de origem. */
export default function QuickParty({ term, params, onCreated, onClose }: QuickBodyProps) {
  const supplier = params?.role === 'Supplier'
  return (
    <QuickFormPanel title={supplier ? 'Novo fornecedor' : 'Novo cliente'} description="Cadastro rápido: o formulário de trás continua como estava."
      saveLabel={supplier ? 'Salvar fornecedor' : 'Salvar cliente'} onClose={onClose}>
      {(embedded) => (
        <NewPartyForm embedded={embedded} role={params?.role} suggestedName={term}
          onDone={(p) => onCreated({ id: p.id, label: p.name, hint: p.document ?? undefined, raw: p })} />
      )}
    </QuickFormPanel>
  )
}
