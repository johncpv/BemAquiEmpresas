import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core'
import { SortableContext, arrayMove, rectSortingStrategy, sortableKeyboardCoordinates, useSortable } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { ArrowLeft, ArrowRight, GripVertical, ImageOff } from 'lucide-react'
import { useEffect, useState } from 'react'
import {
  getDownloadProductPhotoUrl, getGetChannelListingDraftMediaQueryKey, getGetChannelListingDraftQueryKey, getListChannelListingDraftsQueryKey,
  resendChannelListingDraftDescription, retryChannelListingDraftPictures, saveChannelListingDraftDescription, saveChannelListingDraftPictures, useGetChannelListingDraftMedia,
} from '@/api/generated/bemaqui'
import type { DraftPictureDto, ListingDraftMediaDto } from '@/api/generated/model'
import { ApiError, apiBlobUrl } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { moveItem } from '../catalog/gallery'
import {
  descriptionCounter, MEDIA_DICAS, MEDIA_EMPTY_TITLE, MEDIA_ERROR_MESSAGE, pictureChipTone, pictureCounter, picturesInOrder, togglePicture,
} from './drafts'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-60'
const linkButton = 'inline-flex min-h-11 items-center text-sm font-semibold text-primary'
const iconButton = 'inline-flex size-11 items-center justify-center rounded-md border border-border disabled:opacity-40'

type Props = { accountId: string; draftId: string; productId: string; editable: boolean; onNext?: () => void }

/**
 * Seção "Fotos e descrição" da ficha (MKT-06c CA 1, 8 a 12): as fotos da galeria do produto (miniaturas servidas pelo ERP, nunca pelo canal), escolhidas e
 * ordenadas só para este anúncio (arrastar ou teclado; a primeira é a principal), com o motivo de quem não serve e a situação no canal; e a descrição, que é a do
 * produto até ser editada aqui ("Própria deste anúncio"). Avisos de contato não bloqueiam.
 */
export function DraftMediaSection({ accountId, draftId, productId, editable, onNext }: Props) {
  const query = useGetChannelListingDraftMedia(accountId, draftId)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-8 w-1/2" /><Skeleton className="h-32" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar as fotos e a descrição" message={MEDIA_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
  return <MediaForm key={`${query.data.draftId}-${query.data.version}`} media={query.data} accountId={accountId} productId={productId} editable={editable && query.data.editable} onNext={onNext} />
}

function useRefresh(accountId: string, draftId: string) {
  const client = useQueryClient()
  return async (media?: ListingDraftMediaDto) => {
    if (media) client.setQueryData(getGetChannelListingDraftMediaQueryKey(accountId, draftId), media)
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftQueryKey(accountId, draftId) })
    await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(accountId) })
  }
}

function MediaForm({ media, accountId, productId, editable, onNext }: { media: ListingDraftMediaDto; accountId: string; productId: string; editable: boolean; onNext?: () => void }) {
  const refresh = useRefresh(accountId, media.draftId)
  const canPublish = useCan('marketplaces.publish')
  const initialOrder = media.pictures.filter((p) => p.selected).sort((a, b) => (a.position ?? 0) - (b.position ?? 0)).map((p) => p.attachmentId)
  const [order, setOrder] = useState<string[]>(initialOrder)
  const [text, setText] = useState(media.description.text ?? '')
  const [busy, setBusy] = useState(false)
  const sensors = useSensors(useSensor(PointerSensor), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }))
  const picturesChanged = order.join() !== initialOrder.join()
  const textChanged = text !== (media.description.text ?? '')
  const shown = picturesInOrder(media.pictures, order)

  const run = async (action: () => Promise<ListingDraftMediaDto>, done: string, fallback: string) => {
    setBusy(true)
    try {
      const result = await action()
      notifySuccess(done)
      await refresh(result)
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : fallback)
    } finally {
      setBusy(false)
    }
  }

  const savePictures = () => run(() => saveChannelListingDraftPictures(accountId, media.draftId, { attachmentIds: order, version: media.version }),
    'Fotos salvas', 'Não foi possível salvar as fotos. Tente de novo.')
  const saveText = (useProduct: boolean) => run(() => saveChannelListingDraftDescription(accountId, media.draftId, { text: useProduct ? null : text, useProduct, version: media.version }),
    useProduct ? 'Descrição do produto de volta' : 'Descrição salva', 'Não foi possível salvar a descrição. Tente de novo.')
  const retryPictures = () => run(() => retryChannelListingDraftPictures(accountId, media.draftId, { version: media.version }),
    'Fotos de novo na fila', 'Não foi possível pedir o novo envio. Tente de novo.')
  const rejected = media.pictures.some((p) => p.selected && p.chip === 'rejected')
  const resend = () => run(() => resendChannelListingDraftDescription(accountId, media.draftId, { version: media.version }),
    'Reenvio pedido', 'Não foi possível pedir o reenvio. Tente de novo.')

  const onDragEnd = ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) return
    const from = order.indexOf(String(active.id))
    const to = order.indexOf(String(over.id))
    if (from >= 0 && to >= 0) setOrder(arrayMove(order, from, to))
  }

  const openGallery = <Link to="/app/catalogo/produtos/$id" params={{ id: productId }} className={linkButton}>Abrir as fotos do produto</Link>

  return (
    <div className="space-y-5">
      {media.usesPictures ? (
        <div id="ficha-pictures" tabIndex={-1} className="space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="inline-flex items-center text-sm font-semibold">
              Fotos do anúncio<Dica nome="Foto principal do anúncio" texto={MEDIA_DICAS.principal} />
            </h3>
            <span className="text-sm tabular-nums" aria-live="polite">{pictureCounter(order.length, media.maxPictures)}</span>
          </div>
          {media.galleryChanged ? <p role="status" className="rounded-md border border-warn bg-warn-soft p-2 text-sm text-warn-ink">A galeria do produto mudou: confira as fotos.</p> : null}
          {media.pictures.length === 0 ? <EmptyState title={MEDIA_EMPTY_TITLE} action={openGallery} /> : (
            <>
              <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
                <SortableContext items={order} strategy={rectSortingStrategy}>
                  <ul aria-label="Fotos do anúncio" className="grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4">
                    {shown.map((picture) => (
                      <PictureTile key={picture.attachmentId} picture={picture} productId={productId} order={order} editable={editable}
                        onToggle={() => setOrder(togglePicture(order, picture.attachmentId))}
                        onMove={(delta) => setOrder(moveItem(order, order.indexOf(picture.attachmentId), delta))}
                        onPrincipal={() => setOrder([picture.attachmentId, ...order.filter((i) => i !== picture.attachmentId)])} />
                    ))}
                  </ul>
                </SortableContext>
              </DndContext>
              <div className="flex flex-wrap items-center gap-2">
                {editable ? <button type="button" className={primary} disabled={busy || !picturesChanged} onClick={() => void savePictures()}>Salvar fotos</button> : null}
                {rejected && canPublish ? <button type="button" className={secondary} disabled={busy} onClick={() => void retryPictures()}>Tentar de novo as fotos recusadas</button> : null}
                {openGallery}
              </div>
            </>
          )}
        </div>
      ) : <p className="text-sm text-muted-foreground">Este canal não recebe fotos pelo sistema.</p>}

      <div className="space-y-2">
        <label htmlFor="ficha-description" className="flex flex-wrap items-center gap-2 text-sm font-semibold">
          Descrição
          {media.description.own
            ? <span className="inline-flex items-center"><StatusChip tone="info">Própria deste anúncio</StatusChip><Dica nome="Própria deste anúncio" texto={MEDIA_DICAS.propria} /></span>
            : <StatusChip tone="neutral">Do produto</StatusChip>}
        </label>
        <textarea id="ficha-description" className={`${input} min-h-32`} value={text} maxLength={media.description.max} disabled={!editable}
          aria-describedby="ficha-description-contador" onChange={(e) => setText(e.target.value)} />
        <p id="ficha-description-contador" className="text-xs text-muted-foreground tabular-nums">{descriptionCounter(text.length, media.description.max)} · texto simples, sem formatação</p>
        {media.warnings.length > 0 ? (
          <ul aria-label="Atenção" className="space-y-1">
            {media.warnings.map((w) => <li key={`${w.field}-${w.code}`} className="text-sm"><StatusChip tone="warn">Atenção</StatusChip> {w.message}</li>)}
          </ul>
        ) : null}
        {media.description.error ? (
          <p role="alert" className="text-sm text-crit-ink">Descrição não enviada: {media.description.error}</p>
        ) : media.description.sentAt ? <p className="text-sm text-muted-foreground">Enviada ao canal em <span className="tabular-nums">{formatDateTime(media.description.sentAt)}</span></p> : null}
        <div className="flex flex-wrap items-center gap-2">
          {editable ? <button type="button" className={primary} disabled={busy || !textChanged} onClick={() => void saveText(false)}>Salvar descrição</button> : null}
          {editable && media.description.own ? <button type="button" className={secondary} disabled={busy} onClick={() => void saveText(true)}>Voltar à do produto</button> : null}
          {media.description.canResend && canPublish ? <button type="button" className={secondary} disabled={busy} onClick={() => void resend()}>Reenviar descrição</button> : null}
        </div>
      </div>

      {media.issues.length === 0 && onNext ? (
        <p className="text-sm">Fotos e descrição completas. Próximo passo: <button type="button" className={linkButton} onClick={onNext}>{media.nextStep}</button></p>
      ) : null}
    </div>
  )
}

/** Baixa a foto num endereço em memória (blob) e o libera (revokeObjectURL) ao trocar de foto ou sair da tela; sem cache entre telas. */
function usePhotoBlob(url: string | null): { data?: string; failed: boolean } {
  const [state, setState] = useState<{ data?: string; failed: boolean }>({ failed: false })
  useEffect(() => {
    if (!url) return undefined
    let alive = true
    let created: string | undefined
    apiBlobUrl(url).then(
      (blob) => { if (alive) { created = blob; setState({ data: blob, failed: false }) } else URL.revokeObjectURL(blob) },
      () => { if (alive) setState({ failed: true }) },
    )
    return () => {
      alive = false
      if (created) URL.revokeObjectURL(created)
      setState({ failed: false })
    }
  }, [url])
  return state
}

function PictureTile({ picture, productId, order, editable, onToggle, onMove, onPrincipal }: {
  picture: DraftPictureDto; productId: string; order: string[]; editable: boolean; onToggle: () => void; onMove: (delta: -1 | 1) => void; onPrincipal: () => void
}) {
  const index = order.indexOf(picture.attachmentId)
  const selected = index >= 0
  const { attributes, listeners, setNodeRef, transform, transition } = useSortable({ id: picture.attachmentId, disabled: !editable || !selected })
  const pending = picture.chip === 'pending'
  // Miniatura servida pelo ERP (rota do produto), nunca pelo canal. O endereço do arquivo em memória é liberado quando a miniatura sai da tela (achado B6).
  const image = usePhotoBlob(pending ? null : getDownloadProductPhotoUrl(productId, picture.attachmentId))
  const usable = !picture.problem
  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition }}
      className={cn('space-y-2 rounded-md border bg-card p-2', index === 0 ? 'border-primary' : 'border-border', !selected && 'opacity-80')}>
      <div className="relative">
        {image.data ? <img src={image.data} alt={selected ? `Foto ${index + 1} do anúncio` : 'Foto da galeria fora do anúncio'} className="aspect-square w-full rounded-md object-cover" /> : (
          <span className="grid aspect-square w-full place-items-center rounded-md bg-muted text-muted-foreground">
            {image.failed ? <ImageOff aria-hidden="true" className="size-6" /> : null}
            <span className="sr-only">{pending ? 'Em verificação.' : image.failed ? 'Não foi possível carregar a foto.' : 'Carregando a foto.'}</span>
          </span>
        )}
        {editable && selected ? (
          <button type="button" {...attributes} {...listeners} aria-label={`Arrastar a foto ${index + 1}`} className="absolute left-1 top-1 inline-flex size-11 cursor-grab items-center justify-center rounded-md bg-card/90">
            <GripVertical aria-hidden="true" className="size-4" />
          </button>
        ) : null}
      </div>
      <div className="flex flex-wrap items-center gap-1">
        {selected ? <span className="text-xs font-semibold tabular-nums">{index + 1}º</span> : null}
        {index === 0 ? <StatusChip tone="info">Principal</StatusChip> : null}
        {picture.chipLabel ? <StatusChip tone={pictureChipTone(picture.chip)}>{picture.chipLabel}</StatusChip> : null}
      </div>
      {picture.problem ? <p className="text-xs text-muted-foreground">{picture.problem}</p> : null}
      {picture.channelReason ? <p className="text-xs text-crit-ink">Recusada pelo canal: {picture.channelReason}</p> : null}
      {editable ? (
        <div className="space-y-1">
          <label className="flex min-h-11 items-center gap-2 text-sm">
            <input type="checkbox" checked={selected} disabled={!usable && !selected} onChange={onToggle} />
            Usar no anúncio
          </label>
          {selected ? (
            <div className="flex flex-wrap gap-1">
              <button type="button" className={iconButton} disabled={index === 0} onClick={() => onMove(-1)} aria-label={`Mover a foto ${index + 1} para a esquerda`} title="Mover para a esquerda">
                <ArrowLeft aria-hidden="true" className="size-4" />
              </button>
              <button type="button" className={iconButton} disabled={index === order.length - 1} onClick={() => onMove(1)} aria-label={`Mover a foto ${index + 1} para a direita`} title="Mover para a direita">
                <ArrowRight aria-hidden="true" className="size-4" />
              </button>
              {index > 0 ? <button type="button" className={secondary} onClick={onPrincipal}>Tornar principal</button> : null}
            </div>
          ) : null}
        </div>
      ) : null}
    </li>
  )
}
