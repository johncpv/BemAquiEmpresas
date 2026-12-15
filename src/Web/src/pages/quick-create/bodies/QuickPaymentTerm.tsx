import { createPaymentTerm } from '@/api/generated/bemaqui'
import { QuickFormPanel } from '@/components/form/quick-create'
import { notifySuccess } from '@/components/ui/messages'
import { PaymentTermForm } from '@/pages/finance/PaymentTermForm'
import type { QuickBodyProps } from '../types'

/** Condição de pagamento no cadastro rápido (UX-02a): o mesmo formulário, com as parcelas e a prévia embaixo. */
export default function QuickPaymentTerm({ term, onCreated, onClose }: QuickBodyProps) {
  return (
    <QuickFormPanel title="Nova condição de pagamento" description="O formulário de trás continua como estava." saveLabel="Salvar condição" onClose={onClose}>
      {(embedded) => (
        <PaymentTermForm term={null} canEdit embedded={embedded} defaultName={term}
          onSubmit={async (input) => {
            const saved = await createPaymentTerm(input)
            notifySuccess('Condição de pagamento salva')
            await onCreated({ id: saved.id, label: saved.name, raw: saved })
          }} />
      )}
    </QuickFormPanel>
  )
}
