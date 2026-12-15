import type { KeyboardEvent } from 'react'

const NOT_TEXT = new Set(['checkbox', 'radio', 'button', 'submit', 'reset', 'file', 'image'])

/**
 * Enter num campo de texto do painel salva (UX-02 CA 5, UX-02b CA 6). Use no `onKeyDown` do fieldset com os campos do cadastro (não do
 * painel inteiro, para outras seções não dispararem o salvar). Não vale para textarea, botão, combobox, Shift/Ctrl+Enter nem composição
 * de IME. O `stopPropagation` impede que o Enter suba pela árvore do React até o formulário de baixo (o painel fica num portal dentro dele).
 */
export function saveOnEnter(save: () => unknown) {
  return (e: KeyboardEvent) => {
    if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.shiftKey || e.ctrlKey || e.altKey || e.metaKey || e.defaultPrevented) return
    const target = e.target
    if (!(target instanceof HTMLInputElement) || NOT_TEXT.has(target.type) || target.getAttribute('role') === 'combobox') return
    e.preventDefault()
    e.stopPropagation()
    void save()
  }
}
