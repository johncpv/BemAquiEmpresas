import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetQuoteTermsQueryKey, previewQuoteTerms, updateQuoteTerms, useGetQuoteTerms } from '@/api/generated/bemaqui'
import type { QuoteTermsSection, QuoteTermsView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { TermsBlocks } from '@/components/terms/TermsBlocks'
import { TermsEditor } from '@/components/terms/TermsEditor'
import { TERMS_DICAS } from '@/components/terms/terms-editor'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { useCanSettings } from '@/pages/settings/use-can-settings'

const BUTTON = 'inline-flex min-h-11 items-center rounded-md border border-border px-3 py-2 text-sm font-semibold'
const PRIMARY = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Aba "Termos" do orçamento (COM-10a CA 10 a 16): termos do orçamento (vão no PDF do orçamento) e cláusulas do contrato (congeladas no contrato na
 * aprovação). No rascunho, escolhe o modelo (o padrão vem sugerido), ajusta o texto e vê a prévia com os dados reais; depois, só leitura.
 */
export function QuoteTermsTab({ quoteId, onSaved }: { quoteId: string; onSaved?: () => Promise<void> | void }) {
  const query = useGetQuoteTerms(quoteId)
  const client = useQueryClient()
  if (query.isPending) return <Skeleton className="h-64" />
  if (query.isError) return <ErrorState title="Não foi possível carregar os termos." onRetry={() => query.refetch()} />
  const view = query.data
  const saved = async (next: QuoteTermsView) => {
    client.setQueryData(getGetQuoteTermsQueryKey(quoteId), next)
    await onSaved?.()
  }
  return (
    <div className="space-y-6">
      <Section key={`q-${view.version}`} quoteId={quoteId} view={view} section={view.quote} onSaved={saved} />
      <Section key={`c-${view.version}`} quoteId={quoteId} view={view} section={view.contract} onSaved={saved} />
    </div>
  )
}

function Section({ quoteId, view, section, onSaved }: { quoteId: string; view: QuoteTermsView; section: QuoteTermsSection; onSaved: (v: QuoteTermsView) => Promise<void> }) {
  const canSettings = useCanSettings('edit')
  const [text, setText] = useState(section.text ?? '')
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [writing, setWriting] = useState(false)
  const isContract = section.kind === 'contract'
  const title = isContract ? 'Cláusulas do contrato' : 'Termos do orçamento'
  const where = isContract ? 'Ficam no contrato, congeladas na aprovação.' : 'Saem no PDF do orçamento, na seção "Termos e condições".'
  const suggested = section.options.find((o) => o.isDefault) ?? section.options[0]
  const dirty = text !== (section.text ?? '')

  const send = async (templateId: string | null, body: string | null) => {
    setSaving(true)
    setError(null)
    try {
      await onSaved(await updateQuoteTerms(quoteId, { kind: section.kind, templateId, text: body, version: view.version }))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  const heading = (
    <div className="mb-2 flex flex-wrap items-center gap-2">
      <h2 className="text-base font-semibold">{title}</h2>
      {section.frozen ? <StatusChip tone="info">Congelado na aprovação</StatusChip> : null}
      {section.frozen ? <Dica nome="Texto congelado" texto={TERMS_DICAS.congelado} /> : null}
      {section.templateName ? <span className="text-xs text-muted-foreground">Modelo: {section.templateName}{section.templateRevision ? ` (revisão ${section.templateRevision})` : ''}</span> : null}
    </div>
  )

  if (!view.editable) {
    return (
      <section aria-label={title}>
        {heading}
        {section.blocks.length === 0 ? <p className="text-sm text-muted-foreground">Sem {isContract ? 'cláusulas' : 'termos'} neste orçamento.</p>
          : <div className="rounded-md border border-border bg-card p-3"><TermsBlocks blocks={section.blocks} /></div>}
      </section>
    )
  }

  return (
    <section aria-label={title}>
      {heading}
      <p className="mb-3 text-sm text-muted-foreground">{where}</p>
      <div className="mb-3 flex flex-wrap items-end gap-2">
        {section.options.length > 0 ? (
          <ModelPicker section={section} saving={saving} onPick={(id) => send(id, null)} />
        ) : canSettings ? (
          <Link to={'/app/configuracoes/termos' as never} className="text-sm font-semibold text-primary hover:underline">Cadastrar modelo</Link>
        ) : null}
        {section.text ? (
          <ConfirmDialog destructive verb="Remover texto" done="Texto removido" title={`Remover ${isContract ? 'as cláusulas' : 'os termos'}?`} description="O documento sai sem esta seção."
            onConfirm={() => send(null, null)} trigger={<button type="button" className={BUTTON}>Remover texto</button>} />
        ) : null}
      </div>
      {!section.text && !writing ? (
        <EmptyState title={`Sem ${isContract ? 'cláusulas' : 'termos'}.`} description={isContract ? 'O contrato nasce sem cláusulas.' : 'O PDF sai sem esta seção.'}
          action={suggested ? <button type="button" className={PRIMARY} disabled={saving} onClick={() => void send(suggested.id, null)}>Usar o modelo {suggested.name}</button>
            : <button type="button" className={BUTTON} onClick={() => setWriting(true)}>Escrever texto</button>} />
      ) : (
        <>
          <TermsEditor id={`termos-${section.kind}`} value={text} onChange={setText} fields={view.fields}
            previewKey={['quote-terms-preview', quoteId, section.kind]} preview={(t) => previewQuoteTerms(quoteId, { kind: section.kind, text: t })} previewLabel="Prévia com os dados deste orçamento" />
          {error ? <p role="alert" className="mt-2 rounded-md border border-crit-soft bg-card px-3 py-2 text-sm text-crit-ink">{error}</p> : null}
          <div className="mt-2 flex justify-end gap-2">
            {dirty ? <button type="button" className={BUTTON} onClick={() => setText(section.text ?? '')}>Desfazer</button> : null}
            <button type="button" className={PRIMARY} disabled={!dirty || saving} onClick={() => void send(section.templateId ?? null, text)}>{saving ? 'Salvando…' : 'Salvar texto'}</button>
          </div>
        </>
      )}
    </section>
  )
}

/** Trocar o modelo substitui o texto só depois de confirmar (CA 12). */
function ModelPicker({ section, saving, onPick }: { section: QuoteTermsSection; saving: boolean; onPick: (id: string) => Promise<void> }) {
  const [chosen, setChosen] = useState(section.templateId ?? '')
  const option = section.options.find((o) => o.id === chosen)
  const id = `modelo-${section.kind}`
  return (
    <>
      <label htmlFor={id} className="text-sm">
        <span className="block text-xs text-muted-foreground">Modelo</span>
        <select id={id} value={chosen} onChange={(e) => setChosen(e.target.value)} className="mt-1 min-h-11 rounded-md border border-border bg-card px-2">
          <option value="">Escolha um modelo</option>
          {section.options.map((o) => <option key={o.id} value={o.id}>{o.name}{o.isDefault ? ' (padrão)' : ''}</option>)}
        </select>
      </label>
      {option && option.id !== section.templateId ? (
        <ConfirmDialog verb="Trocar modelo" done="Modelo trocado" title={`Substituir o texto pelo modelo ${option.name}?`} description="O texto atual desta seção é trocado pelo do modelo. Ajustes feitos aqui se perdem."
          onConfirm={() => onPick(option.id)} trigger={<button type="button" className={BUTTON} disabled={saving}>Trocar modelo</button>} />
      ) : null}
    </>
  )
}
