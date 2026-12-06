import { useState } from 'react'
import { applyChannelLinkSheet, getExportChannelListingLinksUrl, previewChannelLinkSheet } from '@/api/generated/bemaqui'
import type { LinkBatchResult, SheetPreviewDto } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { notifyError } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { useCan } from '@/pages/use-can'
import { BatchResult } from './LinkBatchPanel'
import { linkVerb, sheetFileError } from './links'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'


/**
 * "Vincular pela planilha" (MKT-00e2 CA 15 e 16): exportar os vínculos (com `marketplaces.view`), preencher o código do produto e a quantidade, enviar e ver a
 * prévia (vinculam, trocam, não mudam e cada linha com erro). Nada é gravado antes de "Vincular N anúncios"; confirmado, vale como um lote, com "Desfazer".
 */
export function LinkSheetPanel({ accountId, open, onOpenChange, onChanged, onShowUnlinked, readOnly }: {
  accountId: string
  open: boolean
  onOpenChange: (open: boolean) => void
  onChanged: () => void
  onShowUnlinked: () => void
  readOnly: boolean
}) {
  return (
    <SidePanel open={open} onOpenChange={onOpenChange} title="Vincular pela planilha" description="Exporte, preencha o código do produto e a quantidade, e envie de volta.">
      {open ? <SheetBody accountId={accountId} onChanged={onChanged} onShowUnlinked={onShowUnlinked} readOnly={readOnly} /> : null}
    </SidePanel>
  )
}

function SheetBody({ accountId, onChanged, onShowUnlinked, readOnly }: { accountId: string; onChanged: () => void; onShowUnlinked: () => void; readOnly: boolean }) {
  const canEdit = useCan('marketplaces.edit') && !readOnly
  const [exporting, setExporting] = useState(false)
  const [sending, setSending] = useState(false)
  const [fileError, setFileError] = useState<string | null>(null)
  const [preview, setPreview] = useState<SheetPreviewDto | null>(null)
  const [result, setResult] = useState<LinkBatchResult | null>(null)
  const [stale, setStale] = useState(false)
  const [lastFile, setLastFile] = useState<File | null>(null)

  const exportNow = async () => {
    setExporting(true)
    try {
      await apiDownload(getExportChannelListingLinksUrl(accountId), 'vinculos-dos-anuncios.xlsx')
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível exportar. Tente de novo.')
    } finally {
      setExporting(false)
    }
  }

  const send = async (file: File | undefined) => {
    setPreview(null)
    setStale(false)
    setLastFile(file ?? null)
    if (!file) return
    const problem = sheetFileError(file)
    setFileError(problem)
    if (problem) return
    setSending(true)
    try {
      setPreview(await previewChannelLinkSheet(accountId, { file }))
    } catch (e) {
      setFileError(e instanceof ApiError ? e.message : 'Não foi possível ler a planilha. Tente de novo.')
    } finally {
      setSending(false)
    }
  }

  const apply = async () => {
    if (!preview) return
    setSending(true)
    try {
      const done = await applyChannelLinkSheet(accountId, {
        items: preview.rows.map((r) => ({ listingId: r.listingId, variationId: r.variationId, productId: r.productId, unitsPerSale: String(r.unitsPerSale), version: r.version ?? null })),
      })
      setResult(done)
      onChanged()
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        // Algum vínculo mudou depois da prévia: nada foi gravado; a prévia some e a tela pede para refazer.
        setPreview(null)
        setStale(true)
        return
      }
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível vincular. Tente de novo.')
    } finally {
      setSending(false)
    }
  }

  if (result) return <BatchResult accountId={accountId} result={result} onUndone={() => { setResult(null); setPreview(null); onChanged() }} onShowUnlinked={onShowUnlinked} />
  const total = preview ? preview.create + preview.swap : 0
  return (
    <div className="space-y-4">
      <section className="space-y-2">
        <h3 className="text-sm font-semibold">1. Exportar</h3>
        <p className="text-sm text-muted-foreground">Uma linha por anúncio ou variação. Preencha só "Código do produto" e "Quantidade por unidade vendida". A sugestão vem numa coluna à parte: confira e copie.</p>
        <button type="button" className={secondary} disabled={exporting} onClick={() => void exportNow()}>Exportar vínculos</button>
      </section>
      {canEdit ? (
        <section className="space-y-2">
          <h3 className="text-sm font-semibold">2. Enviar a planilha preenchida</h3>
          <label className="flex flex-col gap-1 text-sm font-semibold">
            Planilha (.xlsx, até 2 MB)
            <input type="file" accept=".xlsx" disabled={sending} onChange={(e) => void send(e.target.files?.[0])} className="text-sm" aria-describedby="sheet-file-error" />
          </label>
          <p id="sheet-file-error" role="alert" className="text-sm text-crit-ink">{fileError ?? ''}</p>
          {sending && !preview ? <p className="text-sm text-muted-foreground" aria-busy="true">Conferindo a planilha…</p> : null}
        </section>
      ) : null}
      {stale ? (
        <section className="space-y-2 rounded-md border border-border bg-card p-3" role="alert">
          <p className="text-sm font-semibold">Algum vínculo mudou depois da prévia. Nada foi gravado.</p>
          <p className="text-sm text-muted-foreground">Vamos conferir a mesma planilha de novo, com os vínculos de agora, antes de você vincular.</p>
          <button type="button" className={secondary} disabled={sending || !lastFile} onClick={() => void send(lastFile ?? undefined)}>Refazer a prévia</button>
        </section>
      ) : null}
      {preview ? (
        <section className="space-y-2" aria-label="Prévia da planilha">
          <h3 className="text-sm font-semibold">3. Conferir</h3>
          <ul className="grid grid-cols-2 gap-2 text-sm">
            <li><span className="tabular-nums font-semibold">{preview.create}</span> vinculam</li>
            <li><span className="tabular-nums font-semibold">{preview.swap}</span> trocam</li>
            <li><span className="tabular-nums font-semibold">{preview.same}</span> não mudam</li>
            <li><span className="tabular-nums font-semibold">{preview.errors.length}</span> com erro</li>
          </ul>
          {preview.errors.length > 0 ? (
            <ul aria-label="Linhas com erro" className="max-h-48 space-y-1 overflow-y-auto text-sm text-crit-ink">
              {preview.errors.map((e) => <li key={`${e.line}:${e.message}`}>{e.message}</li>)}
            </ul>
          ) : null}
          {preview.rows.filter((r) => r.action === 'Swap').length > 0 ? (
            <ul aria-label="Vínculos que trocam" className="space-y-1 text-sm">
              {preview.rows.filter((r) => r.action === 'Swap').map((r) => <li key={r.line}>Linha {r.line}: {r.title} — <b className="tabular-nums">{r.previousProductCode}</b> → <b className="tabular-nums">{r.productCode}</b></li>)}
            </ul>
          ) : null}
          <button type="button" className={primary} disabled={total === 0 || sending} onClick={() => void apply()}>{linkVerb(total)}</button>
        </section>
      ) : null}
    </div>
  )
}
