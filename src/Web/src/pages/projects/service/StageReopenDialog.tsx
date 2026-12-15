import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetProjectQueryKey, getGetProjectStagesQueryKey, getGetProjectTimelineQueryKey, reopenProjectStage, useGetProjectStageReopenPreview } from '@/api/generated/bemaqui'
import type { ProjectStageReopenPreview, ProjectStagesView, ProjectStageView, ProjectStatus } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { Skeleton } from '@/components/ui/states'
import { REOPEN_VERB, reopenText } from './stages'

const REASON_MAX = 200

/** Bloco de efeito do reabrir (EXE-01b): as etapas que voltam, aceite e entrega desfeitos e as parcelas que voltam a aguardar. */
export function ReopenEffect({ preview }: { preview: ProjectStageReopenPreview }) {
  const lines = preview.lines ?? []
  return (
    <div className="space-y-2" data-testid="efeito-reabrir">
      <p>{reopenText(preview.stages ?? [])}</p>
      {preview.revertsAcceptance ? <p>O aceite do cliente é desfeito.</p> : null}
      {preview.revertsDelivery ? <p>A entrega é desfeita: o projeto volta a Em execução.</p> : null}
      {lines.length === 0 ? <p>Nenhuma parcela volta a aguardar.</p> : (
        <>
          <ul className="space-y-1" aria-label="Parcelas que voltam a aguardar">
            {lines.map((l) => (
              <li key={`${l.sequence}-${l.description}`} className="tabular-nums">
                A parcela {l.description} volta a aguardar{typeof l.amount === 'number' ? <> (<Money value={l.amount} />)</> : null}.
              </li>
            ))}
          </ul>
          {typeof preview.total === 'number' ? <p className="font-semibold tabular-nums">Total que volta a aguardar: <Money value={preview.total} /></p> : null}
        </>
      )}
    </div>
  )
}

/**
 * "Reabrir etapa" (EXE-03c CA 1 a 5): motivo obrigatório (até 200) e o bloco de efeito pela prévia do servidor. Bloqueado (parcela recebida ou
 * cobrada, nota emitida, entrega com parcela ligada, projeto encerrado): o botão fica desabilitado com o motivo e o link "Fazer aditivo".
 */
export function StageReopenDialog({ view, stage, contractId, projectStatus, open, onOpenChange, onDone }: {
  view: ProjectStagesView
  stage: ProjectStageView
  contractId?: string | null
  projectStatus: ProjectStatus
  open: boolean
  onOpenChange: (open: boolean) => void
  onDone?: () => Promise<unknown> | void
}) {
  const client = useQueryClient()
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [tried, setTried] = useState(false)
  const idempotency = useIdempotencyKey()
  const preview = useGetProjectStageReopenPreview(view.projectId, stage.id, { query: { enabled: open } })
  const blocked = preview.data?.blocked ?? []
  const localError = reason.trim() ? null : 'Informe o motivo.'
  const shownReason = errors.reason ?? (tried ? localError : null) ?? undefined

  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetProjectStagesQueryKey(view.projectId) })
    await client.invalidateQueries({ queryKey: getGetProjectQueryKey(view.projectId) })
    await client.invalidateQueries({ queryKey: getGetProjectTimelineQueryKey(view.projectId) })
  }

  const confirm = async () => {
    setTried(true)
    if (localError) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: { reason: [localError] } })
    await reopenProjectStage(view.projectId, stage.id, { version: view.version, expectedStatus: projectStatus, reason: reason.trim() }, idempotency.options)
    idempotency.renew()
    await refresh()
    await onDone?.()
  }

  const onFieldErrors = (e: ApiError) => {
    const next: Record<string, string> = {}
    for (const [key, messages] of Object.entries(e.fields)) next[key] = messages[0] ?? e.message
    setErrors(next)
    return true
  }

  const impact = preview.isPending ? <Skeleton className="h-12" /> : preview.isError
    ? <p>Não foi possível calcular o efeito nas parcelas. <button type="button" onClick={() => void preview.refetch()} className="font-semibold text-primary underline">Tentar de novo</button></p>
    : blocked.length === 0 ? <ReopenEffect preview={preview.data} /> : undefined

  return (
    <ConfirmDialog size="lg" open={open} onOpenChange={onOpenChange} onOpen={() => { setReason(''); setErrors({}); setTried(false) }}
      verb={REOPEN_VERB.verb} done={REOPEN_VERB.done} title={REOPEN_VERB.title}
      description={`${stage.code} ${stage.name}. Use quando o trabalho precisa ser refeito; as etapas seguintes voltam a aguardar.`}
      impact={impact} onConfirm={confirm} onFieldErrors={onFieldErrors} onReload={refresh}
      preconditions={[
        ...(preview.isPending ? [{ ok: false, text: 'Calculando o efeito nas parcelas.' }] : []),
        ...blocked.map((text) => ({ ok: false, text })),
      ]}>
      <Field label="Motivo" required error={shownReason}>
        {(f) => (
          <>
            <textarea {...f} value={reason} maxLength={REASON_MAX} onChange={(e) => { setReason(e.target.value); setErrors({}) }} rows={2} className={inputClass} />
            <span className="block text-right text-xs tabular-nums text-muted-foreground">{reason.length}/{REASON_MAX}</span>
          </>
        )}
      </Field>
      {blocked.length > 0 && contractId ? (
        <p className="text-sm"><Link to={'/app/contratos/$id/aditivos/$aditivoId' as never} params={{ id: contractId, aditivoId: 'novo' } as never} className="font-semibold text-primary hover:underline">Fazer aditivo</Link></p>
      ) : null}
    </ConfirmDialog>
  )
}
