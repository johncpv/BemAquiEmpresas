import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getListMarketplaceNoticeSourcesQueryKey, previewMarketplaceNoticeSources, saveMarketplaceNoticeSources, syncMarketplaceNoticeSources,
  useListMarketplaceNoticeSources,
} from '@/api/generated/bemaqui'
import type { NoticeSourcePreview, NoticeSourceRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-60'

type Tone = 'ok' | 'warn' | 'info' | 'neutral' | 'crit'

/** Situação da recepção dos avisos do canal (MKT-00c3), com o texto da tela. */
const RECEPTION: Record<string, { label: string; tone: Tone; hint: string }> = {
  on: { label: 'Recepção ligada', tone: 'ok', hint: 'Só os avisos que chegam destes endereços são aceitos.' },
  off_no_list: { label: 'Desligada: falta a lista', tone: 'crit', hint: 'Sem a lista, todo aviso deste canal é recusado. Cole a lista oficial e salve para ligar.' },
  off_global: { label: 'Desligada na plataforma', tone: 'neutral', hint: 'A recepção de avisos ainda não foi ligada neste servidor. A lista já vale quando ligar.' },
  no_filter: { label: 'Sem filtro (fora de produção)', tone: 'info', hint: 'Neste ambiente, canal sem lista aceita aviso de qualquer endereço. Em produção, a lista é obrigatória.' },
}

const METHOD: Record<string, string> = { pasted: 'colada à mão', synced: 'sincronizada com a página oficial' }

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

/** Editar a lista (MKT-00c3): texto, "Sincronizar", prévia do que entra e sai e o 2FA para salvar. Tela cheia a 400 px. */
function EditSources({ row, onDone }: { row: NoticeSourceRow; onDone: () => Promise<void> }) {
  const current = row.entries.join('\n')
  const [open, setOpen] = useState(false)
  const [text, setText] = useState(current)
  const [syncToken, setSyncToken] = useState<string | null>(null)
  const [preview, setPreview] = useState<NoticeSourcePreview | null>(null)
  const [totp, setTotp] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const reset = () => { setText(current); setSyncToken(null); setPreview(null); setTotp(''); setError(null) }

  const run = async (action: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    try { await action() } finally { setBusy(false) }
  }
  const showPreview = () => run(async () => {
    try {
      setPreview(await previewMarketplaceNoticeSources(row.channel, { text }))
    } catch (e) {
      setError(errorText(e, 'Não foi possível montar a prévia. Tente de novo.'))
    }
  })
  const sync = () => run(async () => {
    try {
      const result = await syncMarketplaceNoticeSources(row.channel)
      setText(result.entries.join('\n'))
      setSyncToken(result.syncToken ?? null)
      setPreview(result)
    } catch (e) {
      setError(errorText(e, 'Não foi possível ler a página oficial. Cole a lista à mão.'))
    }
  })
  const save = () => run(async () => {
    try {
      await saveMarketplaceNoticeSources(row.channel, { text, syncToken, totpCode: totp, version: row.version })
      setOpen(false)
      notifySuccess('Lista salva')
      await onDone()
    } catch (e) {
      setError(errorText(e, 'Não foi possível salvar. Tente de novo.'))
    }
  })

  const valid = preview !== null && preview.problems.length === 0 && !preview.tooMany
  const changed = preview !== null && (preview.added.length > 0 || preview.removed.length > 0)
  const ready = valid && changed && /^\d{6}$/.test(totp)
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) reset() }}>
      <Dialog.Trigger className={row.entries.length > 0 ? secondary : primary}>{row.entries.length > 0 ? 'Editar lista' : 'Cadastrar lista'}</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed inset-0 z-50 overflow-y-auto bg-popover p-5 text-popover-foreground sm:inset-auto sm:left-1/2 sm:top-[6vh] sm:max-h-[88vh] sm:w-[min(640px,calc(100vw-32px))] sm:-translate-x-1/2 sm:rounded-md sm:border sm:border-border sm:shadow-lg">
          <Dialog.Title className="text-base font-semibold">Origens confiáveis do {row.channelName}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">
            Um IP ou faixa por linha (por exemplo, 203.0.113.7 ou 203.0.113.0/24). Vale para todas as empresas que vendem neste canal.
          </Dialog.Description>
          <div className="mt-3 space-y-3">
            <FormError message={error ?? undefined} />
            <label className="block space-y-1 text-sm">Lista de endereços
              <textarea value={text} onChange={(e) => { setText(e.target.value); setSyncToken(null); setPreview(null) }} rows={8} spellCheck={false}
                className={`${inputClass} font-mono text-xs tabular-nums`} />
            </label>
            <div className="flex flex-wrap gap-2">
              {row.canSync ? <button type="button" className={secondary} disabled={busy} onClick={() => void sync()}>Sincronizar</button> : null}
              <button type="button" className={secondary} disabled={busy} onClick={() => void showPreview()}>Ver prévia</button>
              {row.officialUrl ? <a href={row.officialUrl} target="_blank" rel="noopener noreferrer" className="self-center text-sm underline">Abrir a página oficial</a> : null}
            </div>
            {preview ? <PreviewBlock preview={preview} /> : <p className="text-sm text-muted-foreground">Veja a prévia antes de salvar: ela mostra o que entra e o que sai.</p>}
            {valid && changed ? (
              <form className="space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); if (ready) void save() }}>
                <label className="block space-y-1 text-sm">Código do 2FA
                  <input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} />
                </label>
                <div className="flex justify-end gap-2">
                  <Dialog.Close className={secondary}>Voltar</Dialog.Close>
                  <button type="submit" disabled={busy || !ready} className={primary}>{busy ? 'Salvando…' : 'Salvar lista'}</button>
                </div>
              </form>
            ) : (
              <div className="flex justify-end"><Dialog.Close className={secondary}>Voltar</Dialog.Close></div>
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

/** A prévia: o que entra, o que sai, quantas ficam e as entradas recusadas, com o motivo. */
function PreviewBlock({ preview }: { preview: NoticeSourcePreview }) {
  const nothing = preview.added.length === 0 && preview.removed.length === 0
  return (
    <section aria-label="Prévia" className="space-y-2 rounded-md border border-border p-3 text-sm">
      <p className="tabular-nums">
        Entram <b>{preview.added.length}</b> · saem <b>{preview.removed.length}</b> · ficam <b>{preview.kept}</b> · total <b>{preview.entries.length}</b> de {preview.maxEntries}
      </p>
      {preview.tooMany ? <p role="alert" className="text-crit-ink">A lista passou do teto de {preview.maxEntries} entradas. Use faixas para juntar endereços.</p> : null}
      {preview.problems.length > 0 ? (
        <div role="alert" className="space-y-1">
          <p className="font-semibold text-crit-ink">Corrija antes de salvar:</p>
          <ul className="list-disc pl-5">{preview.problems.map((p, i) => <li key={i}>{p.value ? <code className="text-xs">{p.value}</code> : null}{p.value ? ' — ' : ''}{p.message}</li>)}</ul>
        </div>
      ) : null}
      {preview.entries.length === 0 && preview.problems.length === 0 ? <p className="font-semibold">Lista vazia: a recepção dos avisos deste canal fica desligada em produção.</p> : null}
      {nothing && preview.problems.length === 0 ? <p className="text-muted-foreground">A lista é igual à gravada. Nada a salvar.</p> : null}
      {preview.added.length > 0 ? <Entries title="Entram" items={preview.added} /> : null}
      {preview.removed.length > 0 ? <Entries title="Saem" items={preview.removed} /> : null}
    </section>
  )
}

function Entries({ title, items }: { title: string; items: string[] }) {
  return (
    <div>
      <p className="font-semibold">{title}</p>
      <p className="break-words font-mono text-xs tabular-nums">{items.join(' · ')}</p>
    </div>
  )
}

function SourceCard({ row, refresh }: { row: NoticeSourceRow; refresh: () => Promise<void> }) {
  const reception = RECEPTION[row.reception] ?? { label: row.reception, tone: 'neutral' as const, hint: '' }
  return (
    <li className="space-y-3 rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-2">
        <b className="font-semibold">{row.channelName}</b>
        <StatusChip tone={reception.tone}>{reception.label}</StatusChip>
        <span className="ml-auto"><EditSources row={row} onDone={refresh} /></span>
      </div>
      <p className="text-sm text-muted-foreground">{reception.hint}</p>
      <dl aria-label="Saúde de hoje" className="grid gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
        <div>Recusados hoje por origem fora da lista: <b className="tabular-nums">{row.refusedToday}</b>
          {row.lastRefusedAt ? <span className="text-muted-foreground"> (último em <span className="tabular-nums">{formatDateTime(row.lastRefusedAt)}</span>)</span> : null}
        </div>
        <div>Recusados hoje com a recepção desligada: <b className="tabular-nums">{row.blockedToday}</b></div>
      </dl>
      <div className="text-sm">
        {row.entries.length === 0 ? (
          <p className="text-muted-foreground">Nenhum endereço cadastrado.</p>
        ) : (
          <>
            <p>
              <b className="tabular-nums">{row.entries.length}</b> {row.entries.length === 1 ? 'endereço' : 'endereços'}
              {row.updatedAt ? <> · {METHOD[row.method ?? ''] ?? 'gravada'} em <span className="tabular-nums">{formatDateTime(row.updatedAt)}</span></> : null}
            </p>
            <p className="mt-1 break-words font-mono text-xs tabular-nums text-muted-foreground">{row.entries.join(' · ')}</p>
          </>
        )}
      </div>
    </li>
  )
}

/** Plataforma → Canais de venda → Origens confiáveis (MKT-00c3): os IPs de onde vêm os avisos de cada canal. */
export function PlatformNoticeSourcesPage() {
  const client = useQueryClient()
  const page = useListMarketplaceNoticeSources()
  const refresh = async () => { await client.invalidateQueries({ queryKey: getListMarketplaceNoticeSourcesQueryKey() }) }
  return (
    <>
      <PageHeading title="Origens confiáveis" description="Os endereços de onde cada canal de venda manda os avisos. Aviso de outro endereço é recusado."
        actions={<Link to="/plataforma/canais-de-venda" className={secondary}>Voltar aos canais</Link>} />
      <div className="space-y-4">
        {page.isPending ? <Skeleton className="h-40" /> : null}
        {page.isError ? <ErrorState title="Não foi possível carregar as origens." onRetry={() => void page.refetch()} /> : null}
        {page.data && page.data.length === 0 ? (
          <EmptyState title="Nenhum canal com conector nesta versão." description="A lista aparece aqui quando o sistema tiver o conector de um canal de venda." />
        ) : null}
        {page.data && page.data.length > 0 ? <ul className="space-y-3">{page.data.map((r) => <SourceCard key={r.channel} row={r} refresh={refresh} />)}</ul> : null}
      </div>
    </>
  )
}
