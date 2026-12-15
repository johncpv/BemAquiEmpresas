import { createPaymentMethod } from '@/api/generated/bemaqui'
import { QuickFormPanel } from '@/components/form/quick-create'
import { notifySuccess } from '@/components/ui/messages'
import { PaymentMethodForm } from '@/pages/finance/PaymentMethodForm'
import type { QuickBodyProps } from '../types'

/** Forma de pagamento no cadastro rápido (UX-02a): o mesmo formulário, com o tipo sugerido pela tela de origem. */
export default function QuickPaymentMethod({ term, params, onCreated, onClose }: QuickBodyProps) {
  return (
    <QuickFormPanel title="Nova forma de pagamento" description="Taxas da maquininha você completa depois em Formas de pagamento." saveLabel="Salvar forma" onClose={onClose}>
      {(embedded) => (
        <PaymentMethodForm method={null} canEdit embedded={embedded} defaultName={term} defaultType={params?.paymentMethodType}
          onSubmit={async (input) => {
            const saved = await createPaymentMethod(input)
            notifySuccess('Forma de pagamento salva')
            await onCreated({ id: saved.id, label: saved.name, raw: saved })
          }} />
      )}
    </QuickFormPanel>
  )
}
