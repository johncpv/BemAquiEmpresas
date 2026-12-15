import { useRef } from 'react'
import type { RenamePreview } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'

/**
 * Confirmação do "Renomear" (CFG-02d CA 9): a chave de um valor mudou no rascunho da primeira revisão e há fórmulas livres que usam a chave antiga. Mostra o
 * antes e o depois de cada uma; ao confirmar, a gravação as reescreve. As regras prontas apontam pelo id e não aparecem aqui. Fechar sem confirmar desiste de
 * salvar (o que foi digitado continua na tela).
 */
export function RenameConfirm({ preview, onDone }: { preview: RenamePreview; onDone: (ok: boolean) => void }) {
  const confirmed = useRef(false)
  const keys = preview.renames.map((r) => `${r.oldKey} → ${r.newKey}`).join(', ')
  return (
    <ConfirmDialog open size="lg" verb="Renomear" done="Chave renomeada" title="Renomear e reescrever as fórmulas?"
      onOpenChange={(open) => { if (!open && !confirmed.current) onDone(false) }}
      description={<span>Chave trocada: <b className="font-mono font-semibold">{keys}</b>. {preview.formulas.length === 1 ? '1 fórmula livre usa' : `${preview.formulas.length} fórmulas livres usam`} a chave antiga e será reescrita ao salvar.<Dica nome="Renomear" texto={CONFIGURATOR_DICAS.renomear} /></span>}
      onConfirm={async () => { confirmed.current = true; onDone(true) }}>
      <ul aria-label="Fórmulas que serão reescritas" className="space-y-2 text-sm">
        {preview.formulas.map((f, i) => (
          <li key={i} className="rounded-md border border-border p-2">
            <p className="text-xs font-semibold text-muted-foreground">{f.where}</p>
            <p><span className="text-xs text-muted-foreground">Antes: </span><code className="break-all font-mono text-xs">{f.before}</code></p>
            <p><span className="text-xs text-muted-foreground">Depois: </span><code className="break-all font-mono text-xs">{f.after}</code></p>
          </li>
        ))}
      </ul>
    </ConfirmDialog>
  )
}
