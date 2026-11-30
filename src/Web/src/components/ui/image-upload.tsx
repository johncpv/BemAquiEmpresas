import * as Dialog from '@radix-ui/react-dialog'
import { ImageOff, ImagePlus } from 'lucide-react'
import { type ReactNode, useEffect, useId, useRef, useState } from 'react'
import { ApiError } from '@/api/http'
import { ACCEPTED_IMAGES, type FittedImage, fitImage, formatBytes, type ImagePreset, UNREADABLE_IMAGE } from '@/lib/image-fit'
import { cn } from '@/lib/utils'
import { ConfirmDialog } from './confirm-dialog'
import { StatusChip } from './status-chip'

const buttonClass = 'inline-flex min-h-11 items-center justify-center rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-60'

export interface ImageUploadProps {
  /** Regras do uso: `logo` (1024 px, 1 MB, corta a margem) ou `photo` (2048 px, 5 MB). */
  preset: ImagePreset
  /** O que é a imagem, no singular e em minúsculas ("logo", "foto"): vai nos botões e nas mensagens. */
  noun: 'logo' | 'foto'
  /** Imagem atual (URL já pronta para o `<img>`); sem imagem, o quadro vazio. */
  currentUrl?: string | null
  currentAlt: string
  /** A imagem atual ainda está carregando / não carregou. */
  loading?: boolean
  loadError?: boolean
  /** O antivírus ainda não liberou a imagem nova. */
  pending?: boolean
  canEdit: boolean
  /** Por que ainda não dá para enviar (ex.: "Salve os dados da empresa para enviar o logo."). */
  blockedReason?: string
  hint?: ReactNode
  emptyText?: string
  frame?: 'square' | 'wide'
  /** false: a tela já mostra a imagem atual em destaque; o componente mostra só os botões. */
  showCurrent?: boolean
  onUpload: (file: File) => Promise<void>
  /** Remover a imagem (opcional): pede confirmação. */
  onRemove?: () => Promise<void>
}

/**
 * Envio de imagem que se ajusta sozinho (UX-01): o navegador reduz, comprime e (no logo) corta a margem vazia; a prévia mostra o resultado no fundo claro
 * e no escuro antes de salvar; nada é enviado sem "Salvar". Um componente só para o logo da empresa, o logo do terceiro, a foto do bem e a do produto.
 */
export function ImageUpload(props: ImageUploadProps) {
  const { preset, noun, currentUrl, currentAlt, loading, loadError, pending, canEdit, blockedReason, hint, emptyText, frame = 'square', showCurrent = true, onUpload, onRemove } = props
  const input = useRef<HTMLInputElement>(null)
  const inputId = useId()
  const [processing, setProcessing] = useState(false)
  const [readError, setReadError] = useState<string | null>(null)
  const [fitted, setFitted] = useState<FittedImage | null>(null)
  const Noun = noun === 'logo' ? 'Logo' : 'Foto'

  useEffect(() => () => { if (fitted) URL.revokeObjectURL(fitted.url) }, [fitted])

  const choose = async (file: File) => {
    setReadError(null)
    setProcessing(true)
    try {
      setFitted(await fitImage(file, preset))
    } catch {
      setReadError(UNREADABLE_IMAGE)
    } finally {
      setProcessing(false)
      if (input.current) input.current.value = ''
    }
  }

  // shrink-0: a moldura nunca encolhe; a imagem fica contida nela (size-full + object-contain), sem vazar.
  const box = cn('shrink-0 overflow-hidden', frame === 'wide' ? 'h-24 w-48 max-w-full' : 'size-24')
  let shown: ReactNode
  if (loading) shown = <span aria-hidden="true" className={cn('block animate-pulse rounded-md bg-muted', box)} />
  else if (loadError) shown = <span className={cn('grid place-items-center rounded-md border border-border bg-muted text-muted-foreground', box)}><ImageOff aria-hidden="true" className="size-6" /><span className="sr-only">Não foi possível carregar a imagem.</span></span>
  else if (currentUrl) shown = <span className={cn('grid place-items-center rounded-md border border-border bg-card p-1', box)}><img src={currentUrl} alt={currentAlt} className="size-full object-contain" /></span>
  else shown = <span className={cn('grid place-items-center rounded-md border border-dashed border-border bg-muted px-2 text-center text-xs text-muted-foreground', box)}>{emptyText ?? `Sem ${noun}`}</span>

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-start gap-4">
        {showCurrent ? shown : null}
        {/* basis-56: em coluna estreita (cartão do logo) o texto desce para baixo da imagem, em vez de espremer ao lado. */}
        <div className="min-w-0 flex-1 basis-56 space-y-2">
          {pending ? <StatusChip tone="info">Aguardando verificação</StatusChip> : null}
          {hint ? <p className="text-sm text-muted-foreground">{hint}</p> : null}
          {canEdit ? (
            blockedReason ? <p className="text-sm">{blockedReason}</p> : (
              <div className="flex flex-wrap gap-2">
                <input ref={input} id={inputId} type="file" accept={ACCEPTED_IMAGES} className="sr-only" onChange={(e) => { const f = e.target.files?.[0]; if (f) void choose(f) }} />
                <label htmlFor={inputId} className={cn(buttonClass, 'cursor-pointer', processing && 'pointer-events-none opacity-60')} aria-disabled={processing}>
                  <ImagePlus aria-hidden="true" className="mr-1.5 size-4" />
                  {processing ? 'Ajustando a imagem…' : currentUrl ? `Trocar ${noun}` : `Enviar ${noun}`}
                </label>
                {onRemove && currentUrl ? (
                  <ConfirmDialog verb="Remover" done={`${Noun} removid${noun === 'logo' ? 'o' : 'a'}`} title={`Remover ${noun === 'logo' ? 'o' : 'a'} ${noun}?`}
                    description={noun === 'logo' ? 'Os documentos já aprovados continuam com o logo que tinham.' : undefined}
                    onConfirm={onRemove} trigger={<button type="button" className={buttonClass}>Remover {noun}</button>} />
                ) : null}
              </div>
            )
          ) : null}
          {readError ? <p role="alert" className="text-sm text-crit-ink">{readError}</p> : null}
        </div>
      </div>
      {fitted ? <ImagePreview fitted={fitted} noun={noun} onCancel={() => setFitted(null)} onChooseAnother={() => { setFitted(null); input.current?.click() }} onSave={onUpload} /> : null}
    </div>
  )
}

interface PreviewProps {
  fitted: FittedImage
  noun: 'logo' | 'foto'
  onCancel: () => void
  onChooseAnother: () => void
  onSave: (file: File) => Promise<void>
}

/** Prévia (CA 3): o resultado nos dois fundos, "antes → depois" e os botões; o erro do servidor aparece aqui, sem fechar. */
function ImagePreview({ fitted, noun, onCancel, onChooseAnother, onSave }: PreviewProps) {
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const save = async () => {
    setSending(true)
    setError(null)
    try {
      await onSave(fitted.file)
      onCancel()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : `Não foi possível enviar ${noun === 'logo' ? 'o logo' : 'a foto'}. Tente de novo.`)
      setSending(false)
    }
  }
  const tile = 'grid h-36 place-items-center rounded-md border border-border p-3'
  return (
    <Dialog.Root open onOpenChange={(open) => { if (!open && !sending) onCancel() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-32px)] w-[min(640px,calc(100vw-32px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-md border border-border bg-popover text-popover-foreground shadow-lg max-sm:inset-0 max-sm:max-h-none max-sm:w-full max-sm:translate-x-0 max-sm:translate-y-0 max-sm:rounded-none">
          <div className="flex-1 space-y-4 overflow-y-auto p-5">
            <Dialog.Title className="text-base font-semibold">Prévia {noun === 'logo' ? 'do logo' : 'da foto'}</Dialog.Title>
            <Dialog.Description className="text-sm text-muted-foreground">
              Ajustamos a imagem para você{noun === 'logo' ? ': cortamos a margem vazia, reduzimos e comprimimos' : ': reduzimos e comprimimos'}. Confira nos dois temas antes de salvar.
            </Dialog.Description>
            <div className="grid gap-3 sm:grid-cols-2">
              <figure className="space-y-1">
                <div className={cn(tile, 'bg-preview-light')}><img src={fitted.url} alt={`Prévia no tema claro`} className="size-full object-contain" /></div>
                <figcaption className="text-xs text-muted-foreground">Tema claro</figcaption>
              </figure>
              <figure className="space-y-1">
                <div className={cn(tile, 'bg-preview-dark')}><img src={fitted.url} alt={`Prévia no tema escuro`} className="size-full object-contain" /></div>
                <figcaption className="text-xs text-muted-foreground">Tema escuro</figcaption>
              </figure>
            </div>
            <p className="text-sm tabular-nums" data-testid="image-fit-summary">
              {formatBytes(fitted.originalBytes)} · {fitted.originalWidth} × {fitted.originalHeight} px → {formatBytes(fitted.file.size)} · {fitted.width} × {fitted.height} px
            </p>
            {error ? <p role="alert" className="text-sm text-crit-ink">{error}</p> : null}
          </div>
          <div className="flex flex-wrap justify-end gap-2 border-t border-border px-5 py-3">
            <button type="button" className={buttonClass} disabled={sending} onClick={onCancel}>Cancelar</button>
            <button type="button" className={buttonClass} disabled={sending} onClick={onChooseAnother}>Escolher outra</button>
            <button type="button" disabled={sending} onClick={() => void save()} className="inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">
              {sending ? 'Enviando…' : `Salvar ${noun}`}
            </button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
