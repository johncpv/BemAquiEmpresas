import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core'
import { SortableContext, arrayMove, rectSortingStrategy, sortableKeyboardCoordinates, useSortable } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate } from '@tanstack/react-router'
import { ArrowLeft, ArrowRight, GripVertical, ImageOff, ImagePlus, Star } from 'lucide-react'
import { useEffect, useId, useRef, useState } from 'react'
import {
  deleteProductPhoto, getDownloadProductPhotoUrl, getGetProductGalleryQueryKey, reorderProductPhotos, setProductPhotoVariant, uploadProductPhoto, useGetProductGallery,
} from '@/api/generated/bemaqui'
import type { ProductDetail, ProductGalleryView, ProductPhotoView } from '@/api/generated/model'
import { ApiError, apiBlobUrl } from '@/api/http'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { ACCEPTED_IMAGES, fitImage } from '@/lib/image-fit'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { GALLERY_DICAS, fileError, makePrincipal, moveItem, photoAlt, photoChips, uploadPlan } from './gallery'

const button = 'inline-flex min-h-11 items-center justify-center gap-1.5 rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-60'
const iconButton = 'inline-flex size-11 items-center justify-center rounded-md border border-border disabled:opacity-40'
/** Separador do atributo e do valor no `<select>` (nenhum dos dois tem caractere de controle). */
const SEP = '\u001f'

interface Queued {
  key: string
  name: string
  file?: File
  url?: string
  status: 'ready' | 'sending' | 'sent' | 'failed'
  error?: string
}

/**
 * Bloco "Fotos" do produto (CAT-10b): galeria em grade (a primeira é a principal), envio de várias fotos de uma vez com progresso e erro por arquivo,
 * ordem por arrastar ou pelo teclado ("Mover para a esquerda/direita"), "Tornar principal", marca de variação e exclusão. A tela grava JPEG (plano de
 * vitrine) e mostra a prévia antes de enviar. Na variação, as fotos vêm do pai: dá para enviar (grava no pai, já marcada), mas ordenar e excluir é no pai.
 */
export function ProductGallery({ product, canChannels, onChanged }: { product: ProductDetail; canChannels: boolean; onChanged: () => void }) {
  const query = useGetProductGallery(product.id)
  const client = useQueryClient()
  const navigate = useNavigate()
  const canEdit = useCan('catalog.edit')
  const input = useRef<HTMLInputElement>(null)
  const inputId = useId()
  const [queue, setQueue] = useState<Queued[]>([])
  const [warning, setWarning] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [preparing, setPreparing] = useState(false)
  const [steps, setSteps] = useState(false)
  const [dragOver, setDragOver] = useState(false)

  useEffect(() => () => queue.forEach((q) => q.url && URL.revokeObjectURL(q.url)), [queue])

  const gallery = query.data
  const set = (view: ProductGalleryView) => { client.setQueryData(getGetProductGalleryQueryKey(product.id), view); onChanged() }
  const fail = (e: unknown, fallback: string) => {
    setError(e instanceof ApiError ? e.message : fallback)
    if (e instanceof ApiError && e.status === 409) void query.refetch()
  }

  const choose = async (files: File[]) => {
    if (!gallery || files.length === 0) return
    setError(null)
    const plan = uploadPlan(files.length, gallery.photos.length, gallery.maxPhotos, gallery.uploadsLeftThisHour)
    setWarning(plan.warning)
    setPreparing(true)
    const prepared: Queued[] = []
    for (const [i, file] of files.slice(0, plan.send).entries()) {
      const key = `${Date.now()}-${i}`
      try {
        const fitted = await fitImage(file, 'showcase')
        prepared.push({ key, name: file.name, file: fitted.file, url: fitted.url, status: 'ready' })
      } catch {
        prepared.push({ key, name: file.name, status: 'failed', error: fileError(file.name, 'Tipo não aceito.') })
      }
    }
    setQueue(prepared)
    setPreparing(false)
    if (input.current) input.current.value = ''
  }

  const send = async () => {
    let sent = 0
    let message = ''
    for (const item of queue) {
      if (item.status !== 'ready' || !item.file) continue
      setQueue((q) => q.map((x) => (x.key === item.key ? { ...x, status: 'sending' } : x)))
      try {
        const saved = await uploadProductPhoto(product.id, { file: item.file })
        message = saved.message
        sent++
        setQueue((q) => q.map((x) => (x.key === item.key ? { ...x, status: 'sent' } : x)))
      } catch (e) {
        const text = fileError(item.name, e instanceof ApiError ? e.message : 'Não foi possível enviar.')
        setQueue((q) => q.map((x) => (x.key === item.key ? { ...x, status: 'failed', error: text } : x)))
      }
    }
    if (sent > 0) {
      notifySuccess(sent === 1 ? message || 'Foto enviada' : `${sent} fotos enviadas`)
      setQueue((q) => q.filter((x) => x.status === 'failed'))
      setSteps(true)
      await query.refetch()
      onChanged()
    }
  }

  const saveOrder = async (ids: string[]) => {
    if (!gallery) return
    setError(null)
    try {
      set(await reorderProductPhotos(product.id, { photoIds: ids, version: gallery.version }))
      notifySuccess('Ordem salva')
    } catch (e) {
      fail(e, 'Não foi possível salvar a ordem.')
    }
  }

  const header = (
    <div className="flex flex-wrap items-baseline justify-between gap-2">
      <h2 id="fotos" className="text-base font-semibold">Fotos</h2>
      {gallery ? <span className="text-sm tabular-nums text-muted-foreground">{gallery.photos.length} de {gallery.maxPhotos}</span> : null}
    </div>
  )

  if (query.isPending) {
    return (
      <section aria-labelledby="fotos" aria-busy="true" className="space-y-3">
        {header}
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4" data-testid="gallery-loading">
          {[0, 1, 2, 3].map((i) => <Skeleton key={i} className="aspect-square w-full" />)}
        </div>
      </section>
    )
  }

  if (query.isError || !gallery) {
    return (
      <section aria-labelledby="fotos" className="space-y-3">
        {header}
        <ErrorState title="Não foi possível carregar as fotos" message="Confira a conexão e tente de novo." onRetry={() => void query.refetch()} />
      </section>
    )
  }

  const photos = gallery.photos
  const editable = canEdit && !gallery.fromParent
  const canUpload = canEdit && photos.length < gallery.maxPhotos
  const nextSteps = [
    ...(photos.length > 1 && editable ? [{ label: 'Pôr em ordem', onSelect: () => document.getElementById('fotos-grade')?.querySelector<HTMLElement>('button')?.focus() }] : []),
    ...(canChannels ? [{ label: 'Publicar este produto', onSelect: () => void navigate({ to: '/app/canais/anuncios' } as never) }] : []),
  ]

  const picker = canUpload ? (
    <>
      <input ref={input} id={inputId} type="file" multiple accept={ACCEPTED_IMAGES} className="sr-only"
        onChange={(e) => void choose(Array.from(e.target.files ?? []))} />
      <label htmlFor={inputId} className={cn(button, 'cursor-pointer', preparing && 'pointer-events-none opacity-60')} aria-disabled={preparing}>
        <ImagePlus aria-hidden="true" className="size-4" />{preparing ? 'Ajustando as fotos…' : 'Enviar fotos'}
      </label>
    </>
  ) : null

  return (
    <section aria-labelledby="fotos" className="space-y-3"
      onDragOver={(e) => { if (canUpload) { e.preventDefault(); setDragOver(true) } }} onDragLeave={() => setDragOver(false)}
      onDrop={(e) => { if (!canUpload) return; e.preventDefault(); setDragOver(false); void choose(Array.from(e.dataTransfer.files)) }}>
      {header}
      <p className="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-muted-foreground">
        <span className="inline-flex items-center gap-1">Principal <Dica texto={GALLERY_DICAS.principal} nome="Principal" /></span>
        <span className="inline-flex items-center gap-1">Foto da variação <Dica texto={GALLERY_DICAS.variacao} nome="Foto da variação" /></span>
      </p>
      {gallery.fromParent ? (
        <p className="text-sm text-muted-foreground">
          As fotos vêm do produto pai. A foto enviada aqui grava no pai, já marcada com o valor desta variação. Para ordenar ou excluir,{' '}
          <Link to="/app/catalogo/produtos/$id" params={{ id: gallery.productId }} className="font-semibold text-primary">abra o produto pai</Link>.
        </p>
      ) : null}
      {steps && nextSteps.length > 0 ? <NextSteps steps={nextSteps} onDismiss={() => setSteps(false)} /> : null}
      {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
      {warning ? <p role="status" className="text-sm text-warn-ink">{warning}</p> : null}
      {queue.length > 0 ? <UploadQueue queue={queue} onSend={() => void send()} onCancel={() => { setQueue([]); setWarning(null) }} /> : null}

      {photos.length === 0 ? (
        <EmptyState className={cn(dragOver && 'border-primary')} title="Este produto ainda não tem fotos."
          description="Envie a primeira: ela vira a foto principal. Pode escolher várias de uma vez ou arrastar para cá."
          action={picker} />
      ) : (
        <>
          <PhotoGrid product={product} gallery={gallery} editable={editable} onOrder={(ids) => void saveOrder(ids)}
            onVariant={async (photo, attribute, value) => {
              setError(null)
              try { set(await setProductPhotoVariant(product.id, photo.id, { attribute, value })); notifySuccess('Foto marcada') } catch (e) { fail(e, 'Não foi possível marcar a foto.') }
            }}
            onDelete={async (photo) => { await deleteProductPhoto(product.id, photo.id); await query.refetch(); onChanged() }} />
          {picker ? (
            <div className={cn('flex flex-wrap items-center gap-3 rounded-md border border-dashed border-border p-3', dragOver && 'border-primary')}>
              {picker}
              <span className="text-sm text-muted-foreground">ou arraste as fotos para cá. O sistema reduz e grava em JPEG, sem os dados de localização.</span>
            </div>
          ) : canEdit ? <p className="text-sm text-muted-foreground">A galeria está cheia ({gallery.maxPhotos} fotos). Exclua uma para enviar outra.</p> : null}
        </>
      )}
    </section>
  )
}

/** Prévia do lote (CA 5): o resultado de cada foto antes de enviar, o progresso e o erro por arquivo. */
function UploadQueue({ queue, onSend, onCancel }: { queue: Queued[]; onSend: () => void; onCancel: () => void }) {
  const ready = queue.filter((q) => q.status === 'ready').length
  const busy = queue.some((q) => q.status === 'sending')
  return (
    <div className="space-y-3 rounded-md border border-border bg-card p-3" aria-label="Fotos para enviar" role="group">
      <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4">
        {queue.map((q) => (
          <li key={q.key} className="space-y-1">
            {q.url ? <img src={q.url} alt={`Prévia de ${q.name}`} className="aspect-square w-full rounded-md border border-border bg-preview-light object-contain" /> : (
              <span className="grid aspect-square w-full place-items-center rounded-md border border-border bg-muted text-muted-foreground"><ImageOff aria-hidden="true" className="size-6" /></span>
            )}
            <p className="truncate text-xs" title={q.name}>{q.name}</p>
            {q.status === 'sending' ? <p className="text-xs" role="status">Enviando…</p> : null}
            {q.status === 'sent' ? <p className="text-xs text-ok-ink">Enviada</p> : null}
            {q.error ? <p className="text-xs text-crit-ink" role="alert">{q.error}</p> : null}
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap justify-end gap-2">
        <button type="button" className={button} disabled={busy} onClick={onCancel}>Cancelar</button>
        <button type="button" disabled={busy || ready === 0} onClick={onSend}
          className="inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">
          {busy ? 'Enviando…' : ready === 1 ? 'Enviar 1 foto' : `Enviar ${ready} fotos`}
        </button>
      </div>
    </div>
  )
}

interface GridProps {
  product: ProductDetail
  gallery: ProductGalleryView
  editable: boolean
  onOrder: (ids: string[]) => void
  onVariant: (photo: ProductPhotoView, attribute: string | null, value: string | null) => Promise<void>
  onDelete: (photo: ProductPhotoView) => Promise<void>
}

function PhotoGrid({ product, gallery, editable, onOrder, onVariant, onDelete }: GridProps) {
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }))
  const ids = gallery.photos.map((p) => p.id)
  const onDragEnd = (event: DragEndEvent) => {
    const { active, over } = event
    if (!over || active.id === over.id) return
    onOrder(arrayMove(ids, ids.indexOf(String(active.id)), ids.indexOf(String(over.id))))
  }
  return (
    <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
      <SortableContext items={ids} strategy={rectSortingStrategy}>
        <ul id="fotos-grade" className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4">
          {gallery.photos.map((photo, index) => (
            <PhotoTile key={photo.id} product={product} gallery={gallery} photo={photo} index={index} editable={editable}
              onMove={(delta) => onOrder(moveItem(ids, index, delta))} onPrincipal={() => onOrder(makePrincipal(ids, photo.id))}
              onVariant={onVariant} onDelete={onDelete} />
          ))}
        </ul>
      </SortableContext>
    </DndContext>
  )
}

interface TileProps {
  product: ProductDetail
  gallery: ProductGalleryView
  photo: ProductPhotoView
  index: number
  editable: boolean
  onMove: (delta: -1 | 1) => void
  onPrincipal: () => void
  onVariant: GridProps['onVariant']
  onDelete: GridProps['onDelete']
}

function PhotoTile({ product, gallery, photo, index, editable, onMove, onPrincipal, onVariant, onDelete }: TileProps) {
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: photo.id, disabled: !editable })
  const total = gallery.photos.length
  const n = index + 1
  const image = useQuery({
    queryKey: ['product-photo', product.id, photo.attachmentId],
    queryFn: () => apiBlobUrl(getDownloadProductPhotoUrl(product.id, photo.attachmentId)),
    enabled: !photo.pending,
    staleTime: Infinity,
  })
  const mark = photo.variantAttribute ? `${photo.variantAttribute}${SEP}${photo.variantValue}` : ''
  const options = gallery.attributes.flatMap((a) => a.values.map((v) => ({ value: `${a.name}${SEP}${v}`, label: `${a.name} = ${v}` })))
  if (mark && !options.some((o) => o.value === mark)) options.push({ value: mark, label: `${photo.variantAttribute} = ${photo.variantValue} (não existe mais)` })

  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition }}
      className={cn('space-y-2 rounded-md border bg-card p-2', photo.isPrincipal ? 'border-primary' : 'border-border', isDragging && 'opacity-60')}>
      <div className="relative">
        {photo.pending ? (
          <span className="grid aspect-square w-full place-items-center rounded-md bg-muted px-2 text-center text-xs text-muted-foreground">O antivírus ainda está verificando esta foto.</span>
        ) : image.data ? (
          <img src={image.data} alt={photoAlt(product.saleName, index, total)} className="aspect-square w-full rounded-md object-cover" />
        ) : (
          <span className="grid aspect-square w-full place-items-center rounded-md bg-muted text-muted-foreground">
            {image.isError ? <ImageOff aria-hidden="true" className="size-6" /> : null}
            <span className="sr-only">{image.isError ? 'Não foi possível carregar a foto.' : 'Carregando a foto.'}</span>
          </span>
        )}
        {editable ? (
          <button type="button" {...attributes} {...listeners} aria-label={`Arrastar a foto ${n}`} className="absolute left-1 top-1 inline-flex size-11 cursor-grab items-center justify-center rounded-md bg-card/90">
            <GripVertical aria-hidden="true" className="size-4" />
          </button>
        ) : null}
      </div>
      <div className="flex flex-wrap gap-1">
        {photoChips(photo).map((c) => <StatusChip key={c.text} tone={c.tone}>{c.text}</StatusChip>)}
      </div>
      {editable ? (
        <div className="space-y-2">
          <div className="flex flex-wrap gap-1">
            <button type="button" className={iconButton} disabled={index === 0} onClick={() => onMove(-1)} aria-label={`Mover a foto ${n} para a esquerda`} title="Mover para a esquerda">
              <ArrowLeft aria-hidden="true" className="size-4" />
            </button>
            <button type="button" className={iconButton} disabled={index === total - 1} onClick={() => onMove(1)} aria-label={`Mover a foto ${n} para a direita`} title="Mover para a direita">
              <ArrowRight aria-hidden="true" className="size-4" />
            </button>
            {!photo.isPrincipal ? (
              <button type="button" className={iconButton} onClick={onPrincipal} aria-label={`Tornar a foto ${n} principal`} title="Tornar principal">
                <Star aria-hidden="true" className="size-4" />
              </button>
            ) : null}
          </div>
          {options.length > 0 ? (
            <label className="block space-y-1 text-xs">
              <span>Esta foto é de</span>
              <select value={mark} className={inputClass} onChange={(e) => {
                const [attribute, value] = e.target.value ? e.target.value.split(SEP) : [null, null]
                void onVariant(photo, attribute, value)
              }}>
                <option value="">Todas as variações</option>
                {options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
              </select>
            </label>
          ) : null}
          <ConfirmDialog verb="Excluir" done="Foto excluída" destructive title={`Excluir a foto ${n}?`}
            description="Excluir a foto? Ela sai deste produto e é apagada do sistema. Anúncios já publicados com ela continuam com a cópia do canal."
            onConfirm={() => onDelete(photo)}
            trigger={<button type="button" className={cn(button, 'w-full text-crit-ink')}>Excluir foto</button>} />
        </div>
      ) : null}
    </li>
  )
}
