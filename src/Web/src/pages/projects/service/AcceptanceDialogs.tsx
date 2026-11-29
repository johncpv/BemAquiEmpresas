import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  generateProjectAcceptanceTerm, getDownloadAttachmentUrl, getGetProjectAcceptanceTermQueryKey, getGetProjectQueryKey, getGetProjectRefusalsQueryKey,
  getGetProjectStagesQueryKey, getGetProjectTimelineQueryKey, registerProjectRefusal, sendProjectAcceptanceTerm, useGetProjectAcceptanceTerm,
  useGetProjectAcceptanceTermSendDraft, useGetProjectRefusalPreview, useGetProjectRefusals,
} from '@/api/generated/bemaqui'
import type { ProjectDetail } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Skeleton } from '@/components/ui/states'
import { formatDate } from '@/lib/format'
import { today as todayIso } from '../../finance/receivables/receivables'
import { ReopenEffect } from './StageReopenDialog'

export const NOTES_MAX = 2000
export const REFUSAL_MAX = 500

export const ACCEPTANCE_DICAS = {
  retorno: 'A etapa que precisa ser refeita. Ela volta a Em andamento, as seguintes voltam a aguardar e a entrega é desfeita. Sugerimos a última etapa de execução concluída.',
  envio: 'O termo vai só para um contato do cliente cadastrado com e-mail, com o PDF anexo. A resposta do cliente chega no seu e-mail.',
} as const

/** Situação do envio do termo por extenso. */
export function sendStatusText(status: string): string {
  return status === 'Sent' ? 'Enviado' : status === 'Failed' ? 'Falhou' : status === 'Skipped' ? 'Não enviado' : 'Na fila'
}

function fieldErrors(e: ApiError) {
  const next: Record<string, string> = {}
  for (const [key, messages] of Object.entries(e.fields)) next[key] = messages[0] ?? e.message
  return next
}

/**
 * "Termo de aceite" (EXE-06 CA 1 a 5): observações, "Baixar PDF" (gera e baixa o termo) e, com projects.approve, o envio a um contato do cliente
 * (só os cadastrados com e-mail). Mostra os termos gerados e os envios. Sem contato com e-mail, o envio fica bloqueado com o link para o cadastro.
 */
export function AcceptanceTermDialog({ project: p, canSend, open, onOpenChange }: { project: ProjectDetail; canSend: boolean; open: boolean; onOpenChange: (o: boolean) => void }) {
  const client = useQueryClient()
  const state = useGetProjectAcceptanceTerm(p.id, { query: { enabled: open } })
  const draft = useGetProjectAcceptanceTermSendDraft(p.id, { query: { enabled: open && canSend } })
  const [notes, setNotes] = useState('')
  const [contactId, setContactId] = useState('')
  const [message, setMessage] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [downloading, setDownloading] = useState(false)
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const contacts = draft.data?.contacts ?? []
  const chosen = contactId || draft.data?.defaultContactId || ''
  const text = message || draft.data?.message || ''

  const refresh = () => client.invalidateQueries({ queryKey: getGetProjectAcceptanceTermQueryKey(p.id) })

  const download = async () => {
    setDownloading(true)
    setDownloadError(null)
    try {
      const file = await generateProjectAcceptanceTerm(p.id, { notes: notes.trim() || null })
      await apiDownload(getDownloadAttachmentUrl(file.attachmentId), file.fileName)
      await refresh()
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fields).length > 0) setErrors(fieldErrors(e))
      else setDownloadError(e instanceof ApiError ? e.message : 'Não foi possível gerar o termo. Tente de novo.')
    } finally {
      setDownloading(false)
    }
  }

  const confirm = async () => {
    await sendProjectAcceptanceTerm(p.id, { notes: notes.trim() || null, contactId: chosen, message: text.trim() })
    await refresh()
  }

  const terms = state.data?.terms ?? []
  const sends = state.data?.sends ?? []
  const history = state.isPending ? <Skeleton className="h-10" /> : state.isError
    ? <p className="text-sm">Não foi possível carregar os termos. <button type="button" onClick={() => void state.refetch()} className="font-semibold text-primary underline">Tentar de novo</button></p>
    : (
      <div className="space-y-2 text-sm" data-testid="termos">
        {terms.length === 0 ? <p className="text-muted-foreground">Nenhum termo gerado ainda.</p> : (
          <ul aria-label="Termos gerados" className="space-y-1">
            {terms.map((t) => (
              <li key={t.attachmentId} className="flex flex-wrap justify-between gap-2 tabular-nums">
                <button type="button" className="font-semibold text-primary hover:underline" onClick={() => void apiDownload(getDownloadAttachmentUrl(t.attachmentId), t.fileName)}>{t.fileName}</button>
                <span className="text-muted-foreground">{formatDate(t.createdAt.slice(0, 10))}</span>
              </li>
            ))}
          </ul>
        )}
        {sends.length > 0 ? (
          <ul aria-label="Envios" className="space-y-1">
            {sends.map((s) => <li key={s.id} className="tabular-nums">{s.to} · {sendStatusText(s.status)} · {formatDate(s.createdAt.slice(0, 10))}</li>)}
          </ul>
        ) : null}
      </div>
    )

  const blocked = state.data && !state.data.available ? state.data.blockedReason ?? 'O termo não está disponível agora.' : null
  return (
    <ConfirmDialog size="lg" open={open} onOpenChange={onOpenChange} onOpen={() => { setNotes(''); setContactId(''); setMessage(''); setErrors({}); setDownloadError(null) }}
      verb="Enviar termo" done="Termo enviado" title="Termo de aceite"
      description={`${p.number} — ${p.name}. O termo lista as etapas, o checklist e os entregáveis, sem valores, e traz os campos de assinatura do cliente.`}
      impact={history} onConfirm={confirm} onFieldErrors={(e) => { setErrors(fieldErrors(e)); return true }} onReload={refresh}
      preconditions={[
        ...(blocked ? [{ ok: false, text: blocked }] : []),
        ...(!canSend ? [{ ok: false, text: 'Enviar o termo exige a permissão de aprovar projetos. Você ainda pode baixar o PDF.' }] : []),
        ...(canSend && draft.isSuccess && contacts.length === 0 ? [{ ok: false, text: 'O cliente não tem contato com e-mail. Cadastre um contato para enviar.' }] : []),
      ]}>
      <Field label="Observações" error={errors.notes}>
        {(f) => (
          <>
            <textarea {...f} value={notes} maxLength={NOTES_MAX} rows={3} className={inputClass} onChange={(e) => { setNotes(e.target.value); setErrors({}) }} />
            <span className="block text-right text-xs tabular-nums text-muted-foreground">{notes.length}/{NOTES_MAX}</span>
          </>
        )}
      </Field>
      <div className="space-y-1">
        <button type="button" disabled={downloading || !!blocked} onClick={() => void download()} aria-busy={downloading}
          className="min-h-10 rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-60">
          {downloading ? 'Gerando PDF…' : 'Baixar PDF'}
        </button>
        {downloadError ? <p role="alert" className="text-sm text-destructive">{downloadError}</p> : null}
      </div>
      {canSend ? (
        <>
          <Field label="Contato do cliente" dica={ACCEPTANCE_DICAS.envio} required error={errors.contactId}>
            {(f) => (
              <select {...f} value={chosen} onChange={(e) => { setContactId(e.target.value); setErrors({}) }} className={inputClass}>
                {contacts.length === 0 ? <option value="">Nenhum contato com e-mail</option> : null}
                {contacts.map((c) => <option key={c.id} value={c.id}>{c.name} · {c.email}</option>)}
              </select>
            )}
          </Field>
          {contacts.length === 0 && draft.isSuccess ? (
            <p className="text-sm"><Link to="/app/cadastros/terceiros/$id" params={{ id: p.partyId }} className="font-semibold text-primary hover:underline">Cadastrar contato do cliente</Link></p>
          ) : null}
          <Field label="Mensagem" error={errors.message}>
            {(f) => <textarea {...f} value={text} maxLength={NOTES_MAX} rows={4} className={inputClass} onChange={(e) => { setMessage(e.target.value); setErrors({}) }} />}
          </Field>
        </>
      ) : null}
    </ConfirmDialog>
  )
}

/**
 * "Registrar recusa" (EXE-06 CA 6 a 9): etapa de retorno (sugerida: a última de execução concluída), data (da entrega até hoje), motivo (até 500)
 * e o efeito pela prévia do servidor; bloqueado (parcela cobrada, entrega com parcela), o motivo e "Fazer aditivo".
 */
export function RefusalDialog({ project: p, open, onOpenChange, onDone }: { project: ProjectDetail; open: boolean; onOpenChange: (o: boolean) => void; onDone?: () => Promise<unknown> | void }) {
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const today = todayIso()
  const options = useGetProjectRefusals(p.id, { query: { enabled: open } })
  const [stageId, setStageId] = useState('')
  const [date, setDate] = useState(today)
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [tried, setTried] = useState(false)
  const returnId = stageId || options.data?.suggestedStageId || ''
  const preview = useGetProjectRefusalPreview(p.id, { returnStageId: returnId }, { query: { enabled: open && !!returnId && !!options.data?.allowed } })
  const blocked = preview.data?.blocked ?? []
  const localError = reason.trim() ? null : 'Informe o motivo da recusa.'
  const shownReason = errors.reason ?? (tried ? localError : null) ?? undefined

  const refresh = async () => {
    for (const key of [getGetProjectQueryKey(p.id), getGetProjectStagesQueryKey(p.id), getGetProjectTimelineQueryKey(p.id), getGetProjectRefusalsQueryKey(p.id)]) {
      await client.invalidateQueries({ queryKey: key })
    }
  }

  const confirm = async () => {
    setTried(true)
    if (localError) throw new ApiError(422, { title: 'Revise os campos destacados.', errors: { reason: [localError] } })
    await registerProjectRefusal(p.id, { version: p.version, expectedStatus: p.status, returnStageId: returnId, occurredOn: date, reason: reason.trim() }, idempotency.options)
    idempotency.renew()
    await refresh()
    await onDone?.()
  }

  const impact = options.isPending || (preview.isPending && !!returnId && options.data?.allowed) ? <Skeleton className="h-12" />
    : options.isError || preview.isError
      ? <p>Não foi possível calcular o efeito nas parcelas. <button type="button" onClick={() => { void options.refetch(); void preview.refetch() }} className="font-semibold text-primary underline">Tentar de novo</button></p>
      : preview.data && blocked.length === 0 ? <ReopenEffect preview={preview.data} /> : undefined

  return (
    <ConfirmDialog size="lg" open={open} onOpenChange={onOpenChange} onOpen={() => { setStageId(''); setDate(today); setReason(''); setErrors({}); setTried(false) }}
      verb="Registrar recusa" done="Recusa registrada" title="Registrar recusa do cliente"
      description={`${p.number} — ${p.name}. Use quando o cliente não aceita a entrega: o projeto volta à etapa escolhida para refazer.`}
      impact={impact} onConfirm={confirm} onFieldErrors={(e) => { setErrors(fieldErrors(e)); return true }} onReload={refresh}
      preconditions={[
        ...(options.data && !options.data.allowed ? [{ ok: false, text: options.data.blockedReason ?? 'A recusa não está disponível agora.' }] : []),
        ...blocked.map((text) => ({ ok: false, text })),
      ]}>
      <Field label="Etapa de retorno" dica={ACCEPTANCE_DICAS.retorno} required error={errors.returnStageId}>
        {(f) => (
          <select {...f} value={returnId} onChange={(e) => { setStageId(e.target.value); setErrors({}) }} className={inputClass}>
            {(options.data?.returnOptions ?? []).map((o) => (
              <option key={o.stageId} value={o.stageId}>{o.code} {o.name}{o.stageId === options.data?.suggestedStageId ? ' (sugerida)' : ''}</option>
            ))}
          </select>
        )}
      </Field>
      <Field label="Data da recusa" required error={errors.occurredOn}>
        {(f) => <input {...f} type="date" value={date} min={options.data?.deliveredOn ?? undefined} max={today} onChange={(e) => { setDate(e.target.value); setErrors({}) }} className={inputClass} />}
      </Field>
      <Field label="Motivo" required error={shownReason}>
        {(f) => (
          <>
            <textarea {...f} value={reason} maxLength={REFUSAL_MAX} rows={3} className={inputClass} onChange={(e) => { setReason(e.target.value); setErrors({}) }} />
            <span className="block text-right text-xs tabular-nums text-muted-foreground">{reason.length}/{REFUSAL_MAX}</span>
          </>
        )}
      </Field>
      {blocked.length > 0 ? (
        <p className="text-sm"><Link to={'/app/contratos/$id/aditivos/$aditivoId' as never} params={{ id: p.contractId, aditivoId: 'novo' } as never} className="font-semibold text-primary hover:underline">Fazer aditivo</Link></p>
      ) : null}
    </ConfirmDialog>
  )
}
