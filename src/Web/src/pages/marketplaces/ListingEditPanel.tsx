import { useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import {
  bringChannelListingToDraft, getGetChannelListingEditQueryKey, readChannelListingContent, resendChannelListingDraft, sendChannelListingChanges,
  takeChannelListingFromProduct, undoChannelAdoptionBatch, useGetChannelListingEdit,
} from '@/api/generated/bemaqui'
import type { ListingEditDto, ListingEditFieldDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime, formatMoney } from '@/lib/format'
import { ADOPTED, ADOPTION_DICAS, BELOW_MINIMUM, UNDO_ADOPTION, channelPictureLabel, pricePhrase } from './adoption'
import { CHANGED_IN_CHANNEL, PRODUCT_CHANGED, RESEND_CONFIRM, STATUS_DICAS } from './listingStatus'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * "O que muda no canal" (MKT-06f CA 1, 2, 4 a 6 e 11): o publicado × a ficha, campo a campo, com a trava do canal; "Enviar alterações"; a faixa âmbar de
 * "Alterado no canal" (trazer para a ficha ou reenviar) e de "O produto mudou". O importado mostra "Feito no canal: edite o conteúdo lá".
 */
export function ListingEditPanel({ accountId, listingId, channelName }: { accountId: string; listingId: string; channelName?: string }) {
  const query = useGetChannelListingEdit(accountId, listingId)
  const client = useQueryClient()
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const blockerId = useId()
  const refresh = () => client.invalidateQueries({ queryKey: getGetChannelListingEditQueryKey(accountId, listingId) })
  if (query.isPending) return <div aria-busy="true"><Skeleton className="h-24" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="Não foi possível carregar o que muda no canal." message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
  }
  const edit = query.data
  if (!edit.editable && edit.origin === 'Imported') {
    return (
      <section aria-label="Conteúdo do anúncio" className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
        <p>{edit.notEditableReason}</p>
        {edit.listingUrl ? <a href={edit.listingUrl} target="_blank" rel="noopener noreferrer" className="inline-flex min-h-11 items-center font-semibold text-primary">Ver no {channelName ?? 'canal'}</a> : null}
      </section>
    )
  }
  const version = edit.version ?? 0
  const act = async (fn: () => Promise<ListingEditDto>, done: string) => {
    setBusy(true)
    setMessage(null)
    try {
      await fn()
      setMessage(done)
      await refresh()
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <section aria-label="O que muda no canal" className="space-y-3 rounded-md border border-border bg-card p-3 text-sm">
      <h2 className="font-semibold">O que muda no canal</h2>
      {edit.adopted ? <AdoptedNotes accountId={accountId} edit={edit} onUndo={refresh} /> : null}
      {edit.changedInChannel ? (
        <div className="space-y-2 rounded-md border border-l-4 border-border border-l-warn p-3">
          <p className="inline-flex items-center font-semibold"><StatusChip tone="warn">{CHANGED_IN_CHANNEL}</StatusChip><Dica nome={CHANGED_IN_CHANNEL} texto={STATUS_DICAS.alteradoNoCanal} /></p>
          {edit.channelSummary ? <p>{edit.channelSummary}</p> : null}
          <div className="flex flex-wrap gap-2">
            {edit.canEdit ? <button type="button" className={secondary} disabled={busy}
              onClick={() => void act(() => bringChannelListingToDraft(accountId, listingId, { version }), 'O conteúdo do canal veio para a ficha')}>Trazer para a ficha</button> : null}
            {edit.canPublish ? (
              <ConfirmDialog verb="Reenviar a ficha" done="Ficha reenviada" title="Reenviar a ficha ao canal?" description={RESEND_CONFIRM}
                onConfirm={async () => { await resendChannelListingDraft(accountId, listingId, { version }); await refresh() }}
                trigger={<button type="button" className={secondary} disabled={busy}>Reenviar a ficha</button>} />
            ) : null}
          </div>
        </div>
      ) : null}
      {edit.productChanged ? (
        <div className="space-y-2 rounded-md border border-l-4 border-border border-l-warn p-3">
          <p className="font-semibold">{edit.productSummary ?? PRODUCT_CHANGED}</p>
          {edit.canEdit ? <button type="button" className={secondary} disabled={busy}
            onClick={() => void act(() => takeChannelListingFromProduct(accountId, listingId, { version }), 'A ficha foi atualizada com o produto. Confira e envie.')}>Atualizar a ficha com o produto</button> : null}
        </div>
      ) : null}
      <FieldList fields={edit.changes} />
      {edit.sending ? <p className="text-muted-foreground">{edit.waitingAccount ? 'Aguardando a conta: as alterações saem quando ela voltar.' : 'Enviando alterações…'}</p> : null}
      {edit.updateError ? <p className="text-crit">{edit.updateError}</p> : null}
      {edit.blocker && !edit.sending ? <p id={blockerId} className="text-muted-foreground">{edit.blocker}</p> : null}
      {edit.updatedAt ? <p className="text-xs text-muted-foreground">Últimas alterações aceitas em <span className="tabular-nums">{formatDateTime(edit.updatedAt)}</span></p> : null}
      <div className="flex flex-wrap gap-2">
        {edit.canPublish && edit.canSend ? (
          <ConfirmDialog verb="Enviar alterações" done="Alterações enviadas" title="Enviar as alterações ao canal?"
            description={(edit.summary ?? 'O que mudou na ficha') + '. Só o que mudou vai ao canal, pela fila.'}
            onConfirm={async () => { await sendChannelListingChanges(accountId, listingId, { version }); setMessage('Alterações enviadas para a fila'); await refresh() }}
            trigger={<button type="button" className={primary} disabled={busy}>Enviar alterações</button>} />
        ) : null}
        {edit.canPublish && !edit.canSend ? (
          <button type="button" className={primary} disabled aria-describedby={edit.blocker ? blockerId : undefined}
            title={edit.blocker ?? 'Nada mudou na ficha desde a última publicação.'}>Enviar alterações</button>
        ) : null}
        {edit.canEdit ? <button type="button" className={secondary} disabled={busy}
          onClick={() => void act(async () => { await readChannelListingContent(accountId, listingId); return edit }, 'Leitura do canal pedida')}>Ler o anúncio no canal</button> : null}
      </div>
      <p role="status" aria-live="polite">{message}</p>
    </section>
  )
}

/** MKT-06i: o anúncio adotado — o chip, o preço no canal e pelo sistema, o mínimo que bloqueia o envio, as fotos do canal e "Desfazer adoção". */
function AdoptedNotes({ accountId, edit, onUndo }: { accountId: string; edit: ListingEditDto; onUndo: () => Promise<unknown> }) {
  const price = pricePhrase(edit.channelPrice, edit.systemPrice, formatMoney)
  const pictures = edit.channelPictures ?? 0
  return (
    <div className="space-y-1">
      <p className="flex flex-wrap items-center gap-2">
        <StatusChip tone="info">{ADOPTED}</StatusChip>
        {edit.belowMinimum ? <span className="inline-flex items-center"><StatusChip tone="warn">{BELOW_MINIMUM}</StatusChip><Dica nome={BELOW_MINIMUM} texto={ADOPTION_DICAS.abaixoDoMinimo} /></span> : null}
        {price ? <span className="tabular-nums text-muted-foreground">{price}</span> : null}
      </p>
      {pictures > 0 ? (
        <div className="text-muted-foreground">
          <ul className="flex flex-wrap gap-x-3">{Array.from({ length: pictures }, (_, i) => <li key={i} className="tabular-nums">{channelPictureLabel(i, pictures)}</li>)}</ul>
          <p>As fotos ficam no canal; nenhuma imagem é baixada. Para trocar, use Escolher fotos do produto na ficha.</p>
        </div>
      ) : null}
      {edit.canEdit && edit.canUndoAdoption && edit.adoptionBatchId ? (
        <ConfirmDialog verb={UNDO_ADOPTION} done="Adoção desfeita" title="Desfazer a adoção?"
          description="A ficha criada pela adoção é apagada e o anúncio volta a ser editado só no canal. Nada muda no canal."
          onConfirm={async () => { await undoChannelAdoptionBatch(accountId, edit.adoptionBatchId!); await onUndo() }}
          trigger={<button type="button" className={secondary}>{UNDO_ADOPTION}</button>} />
      ) : null}
    </div>
  )
}

function FieldList({ fields }: { fields: ListingEditFieldDto[] }) {
  if (fields.length === 0) return null
  return (
    <ul className="space-y-1">
      {fields.map((f) => (
        <li key={f.field} className={f.changed ? 'font-semibold' : 'text-muted-foreground'}>
          {f.text}
          {f.lockedReason ? <span className="block text-xs font-normal text-muted-foreground">Não muda: {f.lockedReason}</span> : null}
        </li>
      ))}
    </ul>
  )
}
