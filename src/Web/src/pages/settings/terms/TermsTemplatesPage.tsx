import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  createTermsTemplate, deleteTermsTemplate, getListTermsTemplatesQueryKey, getTermsTemplate, previewTermsTemplate, setDefaultTermsTemplate, updateTermsTemplate,
  useGetTermsCatalog, useListTermsSuggestions, useListTermsTemplates,
} from '@/api/generated/bemaqui'
import type { TermsCatalogView, TermsTemplateSummary } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { TermsEditor } from '@/components/terms/TermsEditor'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDate } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { useCanSettings } from '../use-can-settings'

interface Draft {
  id?: string
  version?: number
  documentType: string
  name: string
  profile: string
  text: string
  isDefault: boolean
}

const BUTTON = 'inline-flex min-h-11 items-center rounded-md border border-border px-3 py-2 text-sm font-semibold'
const PRIMARY = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Configurações → Termos e condições (COM-10a CA 1 a 5): modelos por tipo de documento, com um padrão por tipo; sugestões por perfil "a revisar
 * pelo jurídico" que só viram modelo quando alguém usa. Sem settings.edit, só consulta.
 */
export function TermsTemplatesPage() {
  const canEdit = useCanSettings('edit')
  const client = useQueryClient()
  const list = useListTermsTemplates()
  const catalog = useGetTermsCatalog()
  const suggestions = useListTermsSuggestions()
  const [draft, setDraft] = useState<Draft | null>(null)
  const [showSuggestions, setShowSuggestions] = useState(false)
  const refresh = () => client.invalidateQueries({ queryKey: getListTermsTemplatesQueryKey() })

  if (list.isPending || catalog.isPending) return <><PageHeading title="Configurações: Termos e condições" /><Skeleton className="h-96" /></>
  if (list.isError || catalog.isError) {
    return <><PageHeading title="Configurações: Termos e condições" /><ErrorState title="Não foi possível carregar os modelos." onRetry={() => { void list.refetch(); void catalog.refetch() }} /></>
  }
  const rows = list.data
  const types = catalog.data.types
  const open = async (row: TermsTemplateSummary) => {
    const t = await getTermsTemplate(row.id)
    setDraft({ id: t.id, version: t.version, documentType: t.documentType, name: t.name, profile: t.profile ?? '', text: t.text, isDefault: t.isDefault })
  }

  return (
    <>
      <PageHeading title="Configurações: Termos e condições"
        actions={canEdit && !draft ? (
          <>
            <button type="button" className={BUTTON} onClick={() => setShowSuggestions((v) => !v)}>{showSuggestions ? 'Esconder sugestões' : 'Ver sugestões'}</button>
            <button type="button" className={PRIMARY} onClick={() => setDraft({ documentType: types[0]?.code ?? 'quote', name: '', profile: '', text: '', isDefault: !rows.some((r) => r.documentType === (types[0]?.code ?? 'quote') && r.isDefault) })}>Novo modelo</button>
          </>
        ) : null} />
      {draft ? (
        <TemplateForm draft={draft} catalog={catalog.data} canEdit={canEdit} onCancel={() => setDraft(null)} onSaved={async () => { setDraft(null); await refresh() }} />
      ) : (
        <div className="space-y-4">
          {showSuggestions ? (
            <section aria-label="Sugestões" className="space-y-2">
              {suggestions.isPending ? <Skeleton className="h-24" /> : suggestions.isError ? <ErrorState onRetry={() => suggestions.refetch()} />
                : suggestions.data.length === 0 ? <p className="text-sm text-muted-foreground">Não há sugestões para os perfis da sua empresa.</p>
                : suggestions.data.map((s) => (
                  <div key={s.key} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-card px-3 py-2">
                    <div>
                      <p className="font-semibold">{s.name}</p>
                      <p className="text-xs text-muted-foreground">{s.documentTypeLabel} · {s.profileName} <StatusChip tone="warn">A revisar pelo jurídico</StatusChip></p>
                    </div>
                    <button type="button" className={BUTTON} onClick={() => { setShowSuggestions(false); setDraft({ documentType: s.documentType, name: s.name, profile: s.profile, text: s.text, isDefault: !rows.some((r) => r.documentType === s.documentType && r.isDefault) }) }}>Usar esta sugestão</button>
                  </div>
                ))}
            </section>
          ) : null}
          {rows.length === 0 ? (
            <EmptyState title="Nenhum modelo ainda." description="Sem modelo, orçamentos e contratos saem como hoje, sem termos. Crie um modelo ou comece por uma sugestão do seu perfil."
              action={canEdit ? <button type="button" className={PRIMARY} onClick={() => setShowSuggestions(true)}>Ver sugestões</button> : undefined} />
          ) : types.map((type) => {
            const ofType = rows.filter((r) => r.documentType === type.code)
            return (
              <section key={type.code} aria-label={type.label}>
                <h2 className="mb-2 text-sm font-semibold">{type.label} <span className="font-normal text-muted-foreground">· sai em "{type.section}"</span></h2>
                {ofType.length === 0 ? <p className="text-sm text-muted-foreground">Nenhum modelo para {type.label.toLowerCase()}.</p> : (
                  <ul className="divide-y divide-border rounded-md border border-border bg-card">
                    {ofType.map((r) => (
                      <li key={r.id} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
                        <div className="min-w-0">
                          <button type="button" onClick={() => void open(r)} className="font-semibold text-primary hover:underline">{r.name}</button>
                          {r.isDefault ? <span className="ml-1.5"><StatusChip tone="ok">Padrão</StatusChip></span> : null}
                          <p className="text-xs text-muted-foreground">
                            {r.profile ? `${catalog.data.profiles.find((p) => p.code === r.profile)?.name ?? r.profile} · ` : 'Todos os perfis · '}
                            <span className="tabular-nums">Revisão {r.revision} · {formatDate(r.updatedAt)}</span>
                          </p>
                        </div>
                        {canEdit ? (
                          <div className="flex gap-2">
                            {!r.isDefault ? (
                              <ConfirmDialog verb="Tornar padrão" done="Padrão definido" title={`Tornar "${r.name}" o padrão?`} description="Os novos documentos deste tipo nascem com este texto. Os que já existem não mudam."
                                onConfirm={async () => { await setDefaultTermsTemplate(r.id, { version: r.version }); await refresh() }}
                                trigger={<button type="button" className={BUTTON}>Tornar padrão</button>} />
                            ) : null}
                            <ConfirmDialog destructive verb="Excluir modelo" done="Modelo excluído" title={`Excluir "${r.name}"?`} description="Os documentos que já usaram este modelo guardam a própria cópia e não mudam."
                              onConfirm={async () => { await deleteTermsTemplate(r.id, { version: r.version }); await refresh() }}
                              trigger={<button type="button" className={BUTTON}>Excluir</button>} />
                          </div>
                        ) : null}
                      </li>
                    ))}
                  </ul>
                )}
              </section>
            )
          })}
        </div>
      )}
    </>
  )
}

function TemplateForm({ draft, catalog, canEdit, onCancel, onSaved }: { draft: Draft; catalog: TermsCatalogView; canEdit: boolean; onCancel: () => void; onSaved: () => Promise<void> }) {
  const [form, setForm] = useState(draft)
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const type = catalog.types.find((t) => t.code === form.documentType) ?? catalog.types[0]
  const save = async () => {
    setSaving(true)
    setError(null)
    try {
      const profile = form.profile || null
      if (form.id) await updateTermsTemplate(form.id, { name: form.name, profile, text: form.text, version: form.version ?? 0 })
      else await createTermsTemplate({ documentType: form.documentType, name: form.name, profile, text: form.text, isDefault: form.isDefault })
      await onSaved()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); void save() }}>
      <div className="grid gap-3 sm:grid-cols-3">
        <label className="text-sm">
          <span className="text-xs text-muted-foreground">Tipo de documento</span>
          <select value={form.documentType} disabled={!!form.id || !canEdit} onChange={(e) => setForm({ ...form, documentType: e.target.value })} className="mt-1 block min-h-11 w-full rounded-md border border-border bg-card px-2">
            {catalog.types.map((t) => <option key={t.code} value={t.code}>{t.label}</option>)}
          </select>
        </label>
        <label className="text-sm">
          <span className="text-xs text-muted-foreground">Nome</span>
          <input value={form.name} maxLength={120} required disabled={!canEdit} onChange={(e) => setForm({ ...form, name: e.target.value })} className="mt-1 block min-h-11 w-full rounded-md border border-border bg-card px-2" />
        </label>
        <label className="text-sm">
          <span className="text-xs text-muted-foreground">Perfil de negócio</span>
          <select value={form.profile} disabled={!canEdit} onChange={(e) => setForm({ ...form, profile: e.target.value })} className="mt-1 block min-h-11 w-full rounded-md border border-border bg-card px-2">
            <option value="">Todos os perfis</option>
            {catalog.profiles.map((p) => <option key={p.code} value={p.code}>{p.name}</option>)}
          </select>
        </label>
      </div>
      {!form.id ? (
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={form.isDefault} disabled={!canEdit} onChange={(e) => setForm({ ...form, isDefault: e.target.checked })} className="size-5" />
          Padrão para {type.label.toLowerCase()} (os novos documentos nascem com este texto)
        </label>
      ) : null}
      <TermsEditor id="termos-modelo" value={form.text} onChange={(text) => setForm({ ...form, text })} fields={type.fields}
        previewKey={['terms-template-preview', form.documentType]} preview={(text) => previewTermsTemplate({ documentType: form.documentType, text })} previewLabel="Prévia com dados de exemplo" />
      {error ? <p role="alert" className="rounded-md border border-crit-soft bg-card px-3 py-2 text-sm text-crit-ink">{error}</p> : null}
      <div className="flex flex-wrap justify-end gap-2">
        <button type="button" className={BUTTON} onClick={onCancel}>{canEdit ? 'Cancelar' : 'Voltar'}</button>
        {canEdit ? <button type="submit" className={PRIMARY} disabled={saving}>{saving ? 'Salvando…' : 'Salvar modelo'}</button> : null}
      </div>
    </form>
  )
}
