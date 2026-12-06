import * as Dialog from '@radix-ui/react-dialog'
import { ArrowDown, ArrowUp, Copy, Pencil, Trash2 } from 'lucide-react'
import type { ReactNode } from 'react'
import type { RuleIssueDoc, UsageRef } from '@/api/generated/model'
import { StatusChip } from '@/components/ui/status-chip'
import { btn, btnPrimary } from './fields'

/** Diálogo de edição de uma regra (cálculo, regra de material, verificação): título, corpo, "Salvar" e "Cancelar". */
export function EditDialog({ title, description, children, onSave, onCancel, saveLabel = 'Salvar', error }: { title: string; description?: string; children: ReactNode; onSave: () => void; onCancel: () => void; saveLabel?: string; error?: string }) {
  return (
    <Dialog.Root open onOpenChange={(o) => !o && onCancel()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content onEscapeKeyDown={(e) => { if ((e.target as HTMLElement | null)?.getAttribute?.('aria-expanded') === 'true') e.preventDefault() }} className="fixed left-1/2 top-[5vh] z-50 max-h-[90vh] w-[min(720px,calc(100vw-32px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">{title}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">{description ?? 'Preencha os campos. Ao salvar, a regra entra no rascunho.'}</Dialog.Description>
          <div className="mt-4 space-y-3">{children}</div>
          {error ? <p role="alert" className="mt-3 text-sm text-crit-ink">{error}</p> : null}
          <div className="mt-5 flex justify-end gap-2">
            <button type="button" className={btn} onClick={onCancel}>Cancelar</button>
            <button type="button" className={btnPrimary} onClick={onSave}>{saveLabel}</button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

/** Chip "Com erro" e, quando a regra é livre, "Fórmula livre" (CA 3 e 34). */
export function RuleChips({ rule, extra }: { rule: { issues?: readonly RuleIssueDoc[] | null; ruleKind?: string | null }; extra?: ReactNode }) {
  return (
    <span className="inline-flex flex-wrap items-center gap-1">
      {rule.ruleKind === 'Free' ? <StatusChip tone="neutral">Fórmula livre</StatusChip> : null}
      {rule.issues && rule.issues.length > 0 ? <StatusChip tone="crit">Com erro</StatusChip> : null}
      {extra}
    </span>
  )
}

export function IssueList({ issues }: { issues?: readonly { message: string; start?: number | null }[] | null }) {
  if (!issues || issues.length === 0) return null
  return <ul className="list-disc pl-5 text-xs text-crit-ink">{issues.map((i, n) => <li key={n}>{i.start != null ? `coluna ${i.start + 1}: ` : ''}{i.message}</li>)}</ul>
}

/** Chips "usa: percurso, folga": cada um leva ao valor (CA 23). */
export function UsesChips({ uses, onGo }: { uses: readonly UsageRef[]; onGo: (ref: UsageRef) => void }) {
  if (uses.length === 0) return null
  return (
    <span className="inline-flex flex-wrap items-center gap-1 text-xs"><span className="text-muted-foreground">usa:</span>
      {uses.map((u) => <button key={u.id} type="button" className="rounded-full border border-border px-2 py-0.5 hover:bg-muted" onClick={() => onGo(u)}>{u.label}</button>)}
    </span>
  )
}

export function RowActions({ index, count, onEdit, onUp, onDown, onDuplicate, onDelete, label }: { index: number; count: number; onEdit: () => void; onUp?: () => void; onDown?: () => void; onDuplicate?: () => void; onDelete: () => void; label: string }) {
  const icon = 'size-4'
  return (
    <span className="flex shrink-0 gap-1">
      <button type="button" className={btn} aria-label={`Editar ${label}`} onClick={onEdit}><Pencil aria-hidden="true" className={icon} /></button>
      {onUp ? <button type="button" className={btn} aria-label={`Mover para cima: ${label}`} disabled={index === 0} onClick={onUp}><ArrowUp aria-hidden="true" className={icon} /></button> : null}
      {onDown ? <button type="button" className={btn} aria-label={`Mover para baixo: ${label}`} disabled={index === count - 1} onClick={onDown}><ArrowDown aria-hidden="true" className={icon} /></button> : null}
      {onDuplicate ? <button type="button" className={btn} aria-label={`Duplicar ${label}`} onClick={onDuplicate}><Copy aria-hidden="true" className={icon} /></button> : null}
      <button type="button" className={btn} aria-label={`Excluir ${label}`} onClick={onDelete}><Trash2 aria-hidden="true" className={icon} /></button>
    </span>
  )
}
