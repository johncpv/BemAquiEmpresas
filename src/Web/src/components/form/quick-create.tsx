import * as Dialog from '@radix-ui/react-dialog'
import { Plus } from 'lucide-react'
import { type ReactNode, useId, useRef, useState } from 'react'
import { SidePanel } from '@/components/ui/side-panel'
import type { EmbeddedForm } from './use-embedded-form'

export type { EmbeddedForm } from './use-embedded-form'

/**
 * "+ Novo …" ao lado do rótulo do campo (UX-02 CA 1). O nome acessível é o rótulo sem o "+"; com vários campos iguais na tela (uma linha
 * por item), `ariaLabel` diz de qual é (UX-02b).
 */
export function QuickCreateButton({ label, onClick, ariaLabel }: { label: string; onClick: () => void; ariaLabel?: string }) {
  return (
    <button type="button" onClick={onClick} aria-label={ariaLabel} className="inline-flex items-center gap-1 rounded-sm text-xs font-semibold text-primary hover:underline">
      <Plus aria-hidden="true" className="size-3.5" />
      {label}
    </button>
  )
}

interface QuickFormPanelProps {
  title: string
  description?: string
  /** Rótulo do botão primário (verbo claro: "Salvar fornecedor"). */
  saveLabel: string
  onClose: () => void
  children: (embedded: EmbeddedForm) => ReactNode
}

/**
 * Painel do cadastro rápido (UX-02 CA 2, 5 a 7): o SidePanel com o formulário de cadastro embutido. Foco no primeiro campo, preso no
 * painel e devolvido ao fechar (Radix); Esc, clique fora e "Voltar" passam pela guarda de alteração, cujo "Salvar" usa o `save` do
 * próprio formulário. O formulário é quem chama a API e avisa o chamador; o painel nunca navega.
 */
export function QuickFormPanel({ title, description, saveLabel, onClose, children }: QuickFormPanelProps) {
  const formId = `cadastro-rapido-${useId().replace(/:/g, '')}`
  const [dirty, setDirty] = useState(false)
  const saveRef = useRef<(() => Promise<boolean>) | null>(null)
  const [embedded] = useState<EmbeddedForm>(() => ({
    formId,
    onDirtyChange: setDirty,
    onSaveChange: (save) => { saveRef.current = save },
  }))

  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={title} description={description} initialFocus="first-field"
      dirty={dirty} onSave={async () => (saveRef.current ? saveRef.current() : false)}
      footer={(
        <>
          {/* Dialog.Close: o "Voltar" passa pela guarda de alteração, como o Esc. */}
          <Dialog.Close asChild><button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</button></Dialog.Close>
          <button type="submit" form={formId} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">{saveLabel}</button>
        </>
      )}>
      {children(embedded)}
    </SidePanel>
  )
}
