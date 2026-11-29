import * as Dialog from '@radix-ui/react-dialog'
import { Plus } from 'lucide-react'
import { type ReactNode, useEffect, useId, useRef, useState } from 'react'
import { SidePanel } from '@/components/ui/side-panel'

/**
 * Contrato do formulário de cadastro embutido no painel de cadastro rápido (UX-02). O mesmo componente serve à página de cadastro
 * (sem `embedded`) e ao painel (com `embedded`): com ele, o formulário não monta o UnsavedChangesGuard nem as próprias ações, usa
 * `formId` como id do <form> e informa ao painel o "sujo" e o `save` pelo `useEmbeddedForm`.
 */
export interface EmbeddedForm {
  formId: string
  onDirtyChange: (dirty: boolean) => void
  /** O `save` do formulário (true quando gravou), para o "Salvar" da guarda de alteração do painel. */
  onSaveChange: (save: () => Promise<boolean>) => void
}

const FIRST_FIELD = 'input:not([type=hidden]):not([disabled]), select:not([disabled]), textarea:not([disabled]), button[role=combobox]:not([disabled])'

/** Liga o formulário embutido ao painel: foco no primeiro campo ao montar, "sujo" e `save` atualizados a cada render. */
export function useEmbeddedForm(embedded: EmbeddedForm | undefined, dirty: boolean, save: () => Promise<boolean>) {
  const saveRef = useRef(save)
  saveRef.current = save
  const formId = embedded?.formId
  const onDirtyChange = embedded?.onDirtyChange
  const onSaveChange = embedded?.onSaveChange
  useEffect(() => { onDirtyChange?.(dirty) }, [onDirtyChange, dirty])
  useEffect(() => { onSaveChange?.(() => saveRef.current()) }, [onSaveChange])
  useEffect(() => {
    if (!formId) return
    document.getElementById(formId)?.querySelector<HTMLElement>(FIRST_FIELD)?.focus()
  }, [formId])
}

/** "+ Novo …" ao lado do rótulo do campo (UX-02 CA 1). O nome acessível é o rótulo sem o "+". */
export function QuickCreateButton({ label, onClick }: { label: string; onClick: () => void }) {
  return (
    <button type="button" onClick={onClick} className="inline-flex items-center gap-1 rounded-sm text-xs font-semibold text-primary hover:underline">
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
