import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  adoptChannelListingBatch, approveChannelAdoptionBatch, getListChannelAdoptionBatchesQueryKey, getListChannelListingsQueryKey, previewChannelListingAdoptionBatch,
  refuseChannelAdoptionBatch, retryChannelAdoptionBatch, undoChannelAdoptionBatch, useListChannelAdoptionBatches,
} from '@/api/generated/bemaqui'
import type { AdoptionBatchDto, AdoptionBatchPreviewDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { ADOPT_SELECTED, ADOPTION_DICAS, UNDO_ADOPTION, isReading } from './adoption'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

function useRefresh(accountId: string) {
  const client = useQueryClient()
  return async () => {
    await client.invalidateQueries({ queryKey: getListChannelAdoptionBatchesQueryKey(accountId) })
    await client.invalidateQueries({ queryKey: getListChannelListingsQueryKey(accountId).slice(0, 1) })
  }
}

/**
 * "Adotar os selecionados" (MKT-06i CA 14): a prévia agrupada (quantos entram, quantos ficam fora e por quê, quantos abaixo do mínimo, se fica retido e os tetos),
 * calculada sem gravar e sem chamar o canal, e a confirmação. Só para quem tem Editar.
 */
export function AdoptionBatchBar({ accountId, selected, onDone }: { accountId: string; selected: string[]; onDone: () => void }) {
  const canEdit = useCan('marketplaces.edit')
  const refresh = useRefresh(accountId)
  const [preview, setPreview] = useState<AdoptionBatchPreviewDto | null>(null)
  const [open, setOpen] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (!canEdit) return null
  const ask = async () => {
    setBusy(true)
    setMessage(null)
    try {
      setPreview(await previewChannelListingAdoptionBatch(accountId, { listingIds: selected }))
      setOpen(true)
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível montar a prévia. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="space-y-1">
      {selected.length > 0 ? (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <button type="button" className={secondary} disabled={busy} onClick={() => void ask()}>{ADOPT_SELECTED}</button>
          <Dica nome={ADOPT_SELECTED} texto={ADOPTION_DICAS.adotar} />
        </div>
      ) : null}
      {message ? <p role="status" aria-live="polite" className="text-sm">{message}</p> : null}
      {preview ? (
        <ConfirmDialog open={open} onOpenChange={setOpen} size="lg" verb={ADOPT_SELECTED} done="Adoção pedida" title={`Adotar ${preview.eligible} ${preview.eligible === 1 ? 'anúncio' : 'anúncios'}?`}
          description="Os anúncios no canal não mudam agora. O sistema lê cada um do canal pela fila (só leitura) e cria a ficha; depois você edita por aqui."
          preconditions={[
            { ok: !preview.blocker, text: preview.blocker ?? 'Dentro do teto por dia' },
            { ok: preview.eligible > 0, text: preview.eligible > 0 ? 'Há anúncios elegíveis' : 'Nenhum anúncio marcado pode ser adotado' },
          ]}
          impact={<BatchPreview preview={preview} />}
          onConfirm={async () => {
            const batch = await adoptChannelListingBatch(accountId, { listingIds: selected })
            setMessage(batch.message ?? 'Adoção pedida.')
            onDone()
            await refresh()
          }} />
      ) : null}
    </div>
  )
}

function BatchPreview({ preview }: { preview: AdoptionBatchPreviewDto }) {
  return (
    <div className="space-y-2 text-sm">
      <p className="font-semibold tabular-nums">{preview.summary}</p>
      {preview.held ? <p className="text-warn-ink">Somados às adoções das últimas 24 horas, os anúncios passam do limite de lote da conta: o lote fica retido até alguém com Aprovar confirmar.</p> : null}
      {preview.belowMinimum > 0 ? <p className="tabular-nums">{preview.belowMinimum} abaixo do mínimo: adotados, mas o envio de alterações fica bloqueado até corrigir o preço.</p> : null}
      {preview.notEligible.length > 0 ? (
        <ul className="space-y-0.5 text-muted-foreground">
          {preview.notEligible.map((s) => <li key={s.listingId}><span className="font-semibold">{s.title}</span>: {s.reason}</li>)}
        </ul>
      ) : null}
      <p className="text-xs text-muted-foreground tabular-nums">Teto por adoção: {preview.perBatchMax} · por dia: {preview.perDayMax} (usados nas últimas 24 horas: {preview.usedToday})</p>
    </div>
  )
}

const stateLook: Record<string, { tone: 'ok' | 'warn' | 'crit' | 'info' | 'neutral'; label: string }> = {
  Queued: { tone: 'info', label: 'Em andamento' },
  Held: { tone: 'warn', label: 'Retido para aprovar' },
  Approved: { tone: 'info', label: 'Aprovado' },
  Refused: { tone: 'neutral', label: 'Recusado' },
  Expired: { tone: 'neutral', label: 'Expirado' },
}

/** "Adoções recentes" (CA 14 a 16): o resumo de cada lote, os retidos para aprovar, "Tentar de novo" e "Desfazer adoção". */
export function AdoptionBatches({ accountId }: { accountId: string }) {
  const query = useListChannelAdoptionBatches(accountId, {
    query: { refetchInterval: (q) => (q.state.data?.some((b) => b.pending > 0 && b.state !== 'Held') ? 5000 : false) },
  })
  const canEdit = useCan('marketplaces.edit')
  const canApprove = useCan('marketplaces.approve')
  const refresh = useRefresh(accountId)
  const [message, setMessage] = useState<string | null>(null)
  if (!query.data || query.data.length === 0) return message ? <p role="status" aria-live="polite" className="text-sm">{message}</p> : null
  const act = async (fn: () => Promise<AdoptionBatchDto>) => {
    try {
      const result = await fn()
      setMessage(result.message ?? null)
      await refresh()
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    }
  }
  return (
    <section aria-label="Adoções recentes" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <h2 className="font-semibold">Adoções recentes</h2>
      <ul className="space-y-3">
        {query.data.map((b) => {
          const look = stateLook[b.state] ?? stateLook.Queued
          return (
            <li key={b.id} className="space-y-1">
              <p className="flex flex-wrap items-center gap-2">
                <StatusChip tone={look.tone}>{look.label}</StatusChip>
                <span className="font-semibold tabular-nums">{b.summary}</span>
                {b.pending > 0 && b.state !== 'Held' ? <span className="text-muted-foreground tabular-nums">· {b.pending} lendo no canal…</span> : null}
              </p>
              <ul className="space-y-0.5 text-muted-foreground">
                {b.items.filter((i) => i.reason || i.draftId).map((i) => (
                  <li key={i.listingId}>
                    <span className="font-semibold">{i.title}</span>
                    {i.reason ? <>: {i.reason}</> : null}
                    {i.draftId ? <> · <Link to="/app/canais/fichas/$id" params={{ id: i.draftId }} search={{ conta: accountId } as never} className="font-semibold text-primary">Editar a ficha</Link></> : null}
                  </li>
                ))}
              </ul>
              <div className="flex flex-wrap gap-2">
                {b.state === 'Held' && canApprove ? (
                  <>
                    <ConfirmDialog verb="Aprovar" done="Lote aprovado" title={`Aprovar a adoção de ${b.items.length} anúncios?`} description="Os anúncios vão ser lidos do canal pela fila (só leitura) e adotados."
                      onConfirm={async () => { const r = await approveChannelAdoptionBatch(accountId, b.id, { version: b.version }); setMessage(r.message ?? null); await refresh() }}
                      trigger={<button type="button" className={secondary}>Aprovar</button>} />
                    <ConfirmDialog verb="Recusar" done="Lote recusado" title="Recusar o lote?" description="Nenhum anúncio é lido nem adotado."
                      onConfirm={async () => { const r = await refuseChannelAdoptionBatch(accountId, b.id, { version: b.version }); setMessage(r.message ?? null); await refresh() }}
                      trigger={<button type="button" className={secondary}>Recusar</button>} />
                  </>
                ) : null}
                {canEdit && b.canRetry && !isReading(b.state) ? (
                  <button type="button" className={secondary} onClick={() => void act(() => retryChannelAdoptionBatch(accountId, b.id))}>Tentar de novo</button>
                ) : null}
                {canEdit && b.canUndo ? (
                  <ConfirmDialog verb={UNDO_ADOPTION} done="Adoção desfeita" title="Desfazer a adoção deste lote?"
                    description="As fichas ainda não editadas são apagadas e os anúncios voltam a ser editados só no canal. Nada muda no canal."
                    onConfirm={async () => { const r = await undoChannelAdoptionBatch(accountId, b.id); setMessage(r.message ?? null); await refresh() }}
                    trigger={<button type="button" className={secondary}>{UNDO_ADOPTION}</button>} />
                ) : null}
              </div>
            </li>
          )
        })}
      </ul>
      <p role="status" aria-live="polite">{message}</p>
    </section>
  )
}
