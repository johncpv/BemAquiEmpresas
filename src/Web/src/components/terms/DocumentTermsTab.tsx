import { useQueryClient, type QueryKey } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import type { DocumentTermsInput, DocumentTermsView, TermsPreview } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCanSettings } from '@/pages/settings/use-can-settings'
import { TermsBlocks } from './TermsBlocks'
import { TermsEditor } from './TermsEditor'
import { TERMS_DICAS } from './terms-editor'

const BUTTON = 'inline-flex min-h-11 items-center rounded-md border border-border px-3 py-2 text-sm font-semibold'
const PRIMARY = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

export interface DocumentTermsCopy {
  /** Nome do documento no texto: "pedido", "aditivo", "OS". */
  document: string
  /** Onde o texto sai ("Sai no PDF do pedido enviado ao fornecedor."). */
  where: string
  /** Quando congela ("na aprovação", "no início da OS"). */
  freezesAt: string
  /** Por que não dá mais para editar, quando não está congelado ("Só no rascunho."). */
  readOnlyReason: string
}

interface DocumentTermsTabProps {
  query: { isPending: boolean; isError: boolean; data?: DocumentTermsView; refetch: () => unknown }
  queryKey: QueryKey
  save: (input: DocumentTermsInput) => Promise<DocumentTermsView>
  preview: (text: string) => Promise<TermsPreview>
  previewKey: readonly unknown[]
  copy: DocumentTermsCopy
  onSaved?: () => Promise<void> | void
}

/**
 * Aba "Termos" de um documento (COM-10b): mesma tela do orçamento (COM-10a) para aditivo, pedido de venda, pedido de compra, cotação e OS. Enquanto
 * dá para editar, escolhe o modelo (o padrão vem sugerido), ajusta o texto e vê a prévia com os dados reais; congelado, só leitura.
 */
export function DocumentTermsTab({ query, queryKey, save, preview, previewKey, copy, onSaved }: DocumentTermsTabProps) {
  const client = useQueryClient()
  if (query.isPending) return <Skeleton className="h-64" />
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar os termos." onRetry={() => void query.refetch()} />
  const saved = async (next: DocumentTermsView) => {
    client.setQueryData(queryKey, next)
    await onSaved?.()
  }
  return <Section key={`${query.data.version}-${query.data.frozen}`} view={query.data} save={save} preview={preview} previewKey={previewKey} copy={copy} onSaved={saved} />
}

interface SectionProps extends Pick<DocumentTermsTabProps, 'save' | 'preview' | 'previewKey' | 'copy'> {
  view: DocumentTermsView
  onSaved: (v: DocumentTermsView) => Promise<void>
}

function Section({ view, save, preview, previewKey, copy, onSaved }: SectionProps) {
  const canSettings = useCanSettings('edit')
  const [text, setText] = useState(view.text ?? '')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [writing, setWriting] = useState(false)
  const suggested = view.options.find((o) => o.isDefault) ?? view.options[0]
  const dirty = text !== (view.text ?? '')

  const send = async (templateId: string | null, body: string | null) => {
    setSaving(true)
    setError(null)
    try {
      await onSaved(await save({ templateId, text: body, version: view.version }))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  const heading = (
    <div className="mb-2 flex flex-wrap items-center gap-2">
      <h2 className="text-base font-semibold">{view.section}</h2>
      {view.frozen ? <StatusChip tone="info">Congelado {copy.freezesAt}</StatusChip> : null}
      {view.frozen ? <Dica nome="Texto congelado" texto={TERMS_DICAS.congelado} /> : null}
      {view.templateName ? <span className="text-xs text-muted-foreground">Modelo: {view.templateName}{view.templateRevision ? ` (revisão ${view.templateRevision})` : ''}</span> : null}
    </div>
  )

  if (!view.editable) {
    return (
      <section aria-label={view.section}>
        {heading}
        {!view.frozen ? <p className="mb-2 text-sm text-muted-foreground">{copy.readOnlyReason}</p> : null}
        {view.blocks.length === 0 ? <p className="text-sm text-muted-foreground">Sem termos neste {copy.document}.</p>
          : <div className="rounded-md border border-border bg-card p-3"><TermsBlocks blocks={view.blocks} /></div>}
      </section>
    )
  }

  return (
    <section aria-label={view.section}>
      {heading}
      <p className="mb-3 text-sm text-muted-foreground">{copy.where} O texto congela {copy.freezesAt}.</p>
      <div className="mb-3 flex flex-wrap items-end gap-2">
        {view.options.length > 0 ? (
          <ModelPicker view={view} saving={saving} onPick={(id) => send(id, null)} />
        ) : canSettings ? (
          <Link to={'/app/configuracoes/termos' as never} className="text-sm font-semibold text-primary hover:underline">Cadastrar modelo</Link>
        ) : null}
        {view.text ? (
          <ConfirmDialog destructive verb="Remover texto" done="Texto removido" title="Remover os termos?" description={`O ${copy.document} sai sem esta seção.`}
            onConfirm={() => send(null, null)} trigger={<button type="button" className={BUTTON}>Remover texto</button>} />
        ) : null}
      </div>
      {!view.text && !writing ? (
        <EmptyState title="Sem termos." description={`O ${copy.document} sai sem esta seção, como antes.`}
          action={suggested ? <button type="button" className={PRIMARY} disabled={saving} onClick={() => void send(suggested.id, null)}>Usar o modelo {suggested.name}</button>
            : <button type="button" className={BUTTON} onClick={() => setWriting(true)}>Escrever texto</button>} />
      ) : (
        <>
          <TermsEditor id={`termos-${view.documentType}`} value={text} onChange={setText} fields={view.fields}
            previewKey={[...previewKey]} preview={preview} previewLabel={`Prévia com os dados deste ${copy.document}`} />
          {error ? <p role="alert" className="mt-2 rounded-md border border-crit-soft bg-card px-3 py-2 text-sm text-crit-ink">{error}</p> : null}
          <div className="mt-2 flex justify-end gap-2">
            {dirty ? <button type="button" className={BUTTON} onClick={() => setText(view.text ?? '')}>Desfazer</button> : null}
            <button type="button" className={PRIMARY} disabled={!dirty || saving} onClick={() => void send(view.templateId ?? null, text)}>{saving ? 'Salvando…' : 'Salvar texto'}</button>
          </div>
        </>
      )}
    </section>
  )
}

/** Trocar o modelo substitui o texto só depois de confirmar (como no orçamento). */
function ModelPicker({ view, saving, onPick }: { view: DocumentTermsView; saving: boolean; onPick: (id: string) => Promise<void> }) {
  const [chosen, setChosen] = useState(view.templateId ?? '')
  const option = view.options.find((o) => o.id === chosen)
  const id = `modelo-${view.documentType}`
  return (
    <>
      <label htmlFor={id} className="text-sm">
        <span className="block text-xs text-muted-foreground">Modelo</span>
        <select id={id} value={chosen} onChange={(e) => setChosen(e.target.value)} className="mt-1 min-h-11 rounded-md border border-border bg-card px-2">
          <option value="">Escolha um modelo</option>
          {view.options.map((o) => <option key={o.id} value={o.id}>{o.name}{o.isDefault ? ' (padrão)' : ''}</option>)}
        </select>
      </label>
      {option && option.id !== view.templateId ? (
        <ConfirmDialog verb="Trocar modelo" done="Modelo trocado" title={`Substituir o texto pelo modelo ${option.name}?`} description="O texto atual é trocado pelo do modelo. Ajustes feitos aqui se perdem."
          onConfirm={() => onPick(option.id)} trigger={<button type="button" className={BUTTON} disabled={saving}>Trocar modelo</button>} />
      ) : null}
    </>
  )
}
