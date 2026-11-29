import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { createItem, useGetItem, useListWarrantyDefaults } from '@/api/generated/bemaqui'
import type { ItemDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { FormActions, FormError } from '@/components/form/form'
import { FormLayout } from '@/components/layout/form-layout'
import { type EmbeddedForm, useEmbeddedForm } from '@/components/form/use-embedded-form'
import { UnsavedChangesGuard } from '@/components/form/UnsavedChangesGuard'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { notifySuccess } from '@/components/ui/messages'
import { PageHeading } from '@/shell/PageHeading'
import { draftErrors, emptyDraft, fromItem, type ItemDraft, toInput } from './item-draft'
import { ItemFields } from './ItemFields'

/** Novo item (CAD-02a CA 6 a 12, molde "cadastro em seções"); com ?duplicar=id, vem com os dados de outro item, sem o código (CA 18). */
export function NewItemPage() {
  const { duplicar } = useSearch({ strict: false }) as { duplicar?: string }
  const source = useGetItem(duplicar ?? '', { query: { enabled: !!duplicar } })
  // A garantia padrão precisa estar carregada antes da escolha do tipo, que a usa como sugestão (CA 12).
  const warranties = useListWarrantyDefaults()
  if ((duplicar && source.isPending) || warranties.isPending) return <Skeleton className="h-96 max-w-4xl" />
  if (warranties.isError) return <ErrorState onRetry={() => warranties.refetch()} />
  if (duplicar && (source.isError || !source.data)) return <ErrorState title="Não foi possível carregar o item a duplicar." onRetry={() => source.refetch()} />
  return <NewItemPageForm key={duplicar ?? 'novo'} source={duplicar ? source.data : undefined} />
}

function NewItemPageForm({ source }: { source?: ItemDetail }) {
  const navigate = useNavigate()
  return (
    <>
      <PageHeading title={source ? `Novo item (cópia de ${source.code})` : 'Novo item'} description="Comece pelo tipo: ele sugere o lote, a série e a garantia." />
      <FormLayout>
        <NewItemForm source={source} onCreated={(saved) => navigate({ to: '/app/estoque/itens/$id', params: { id: saved.id }, search: { novo: '1' }, ignoreBlocker: true } as never)} />
      </FormLayout>
    </>
  )
}

interface NewItemFormProps {
  source?: ItemDetail
  suggestedName?: string
  /** Depois de gravar: a página abre a ficha; o cadastro rápido seleciona no campo (UX-02). */
  onCreated: (saved: ItemDetail) => Promise<unknown> | void
  /** Embutido no painel do cadastro rápido (UX-02): sem a guarda e sem as ações próprias. */
  embedded?: EmbeddedForm
}

/**
 * O formulário do item novo, o mesmo na página e no cadastro rápido (UX-02 CA 2). Precisa da garantia padrão carregada antes
 * (quem monta confere), porque a escolha do tipo a usa como sugestão (CA 12).
 */
export function NewItemForm({ source, suggestedName = '', onCreated, embedded }: NewItemFormProps) {
  const [initial] = useState<ItemDraft>(() => (source ? fromItem(source, true) : { ...emptyDraft(), name: suggestedName.slice(0, 150) }))
  const [draft, setDraft] = useState(initial)
  const [submitted, setSubmitted] = useState(false)
  const [server, setServer] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const local = draftErrors(draft, true)
  const errors: Partial<Record<string, string>> = { ...(submitted ? local : {}), ...Object.fromEntries(Object.entries(server?.fields ?? {}).map(([k, v]) => [k, v[0]])) }
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)

  const save = async () => {
    setSubmitted(true)
    if (Object.keys(local).length) return false
    try {
      const saved = await createItem(toInput(draft))
      notifySuccess('Item salvo')
      await onCreated(saved)
      return true
    } catch (e) {
      setServer(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o item.', fields: {} })
      return false
    }
  }
  useEmbeddedForm(embedded, dirty, save)

  return (
    // stopPropagation: no cadastro rápido, o formulário fica num portal dentro de outro formulário, e o submit não pode subir para ele.
    <form id={embedded?.formId} noValidate onSubmit={(e) => { e.preventDefault(); e.stopPropagation(); void save() }} className="space-y-5">
      {embedded ? null : <UnsavedChangesGuard when={dirty} onSave={save} />}
      <FormError message={server && Object.keys(server.fields).length === 0 ? server.message : undefined} />
      <ItemFields draft={draft} onChange={(d) => { setServer(null); setDraft(d) }} errors={errors} readOnly={false} active />
      {embedded ? null : (
        <FormActions sticky dirty={dirty}>
          <Link to="/app/estoque/itens" className="rounded-md border border-border px-3 py-2 text-center text-sm font-semibold">Voltar</Link>
          <button type="submit" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar item</button>
        </FormActions>
      )}
    </form>
  )
}