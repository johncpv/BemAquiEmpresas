import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { applyItemsSupplyMode, getListItemsQueryKey, previewItemsSupplyMode } from '@/api/generated/bemaqui'
import type { SupplyMode, SupplyModeBatchPreview } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { supplyBatchCopy } from './supply-mode'

interface Props {
  /** Itens marcados na lista (até 500 por vez). */
  ids: string[]
  mode: SupplyMode
  onDone: () => void
}

/**
 * "Marcar como fabricado / comprado" em lote (CFG-05a CA 3): a prévia diz quantos itens mudam e, ao marcar Fabricado, quantas linhas da solicitação
 * de compra automática saem e de quais solicitações; só depois da confirmação grava. Nada muda sozinho.
 */
export function SupplyModeBatch({ ids, mode, onDone }: Props) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const [preview, setPreview] = useState<SupplyModeBatchPreview | null>(null)
  const [failed, setFailed] = useState(false)
  const copy = supplyBatchCopy(mode, preview, ids.length, failed)
  const load = () => {
    setPreview(null)
    setFailed(false)
    if (ids.length === 0 || ids.length > 500) return
    void previewItemsSupplyMode({ itemIds: ids, supplyMode: mode }).then(setPreview).catch(() => setFailed(true))
  }

  return (
    <ConfirmDialog
      verb={copy.verb} done={copy.done} size="lg" open={open} onOpenChange={setOpen} onOpen={load}
      title={copy.title}
      description={copy.description}
      preconditions={copy.preconditions}
      impact={preview ? (
        <div className="space-y-2 text-sm">
          <dl className="grid grid-cols-2 gap-x-4 gap-y-1 tabular-nums">
            <dt className="text-muted-foreground">Itens que mudam</dt><dd>{preview?.willChange ?? '…'}</dd>
            <dt className="text-muted-foreground">Já estão assim</dt><dd>{preview?.alreadyThere ?? '…'}</dd>
            {mode === 'Make' ? (
              <>
                <dt className="text-muted-foreground">Linhas de compra automática que saem</dt><dd>{preview?.linesLeaving ?? '…'}</dd>
                <dt className="text-muted-foreground">Linhas que ficam para você decidir</dt><dd>{preview?.linesStaying ?? '…'}</dd>
              </>
            ) : null}
          </dl>
          {copy.requests ? <p>{copy.requests}</p> : null}
        </div>
      ) : undefined}
      onConfirm={async () => {
        await applyItemsSupplyMode({ itemIds: ids, supplyMode: mode })
        await queryClient.invalidateQueries({ queryKey: getListItemsQueryKey() })
        onDone()
      }}
      trigger={<button type="button" disabled={ids.length === 0 || ids.length > 500} className="inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-50">{copy.button} ({ids.length})</button>}
    />
  )
}
