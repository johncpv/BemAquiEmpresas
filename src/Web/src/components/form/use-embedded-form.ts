import { useEffect, useLayoutEffect, useRef } from 'react'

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
  useLayoutEffect(() => { saveRef.current = save })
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
