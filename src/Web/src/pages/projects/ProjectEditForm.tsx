import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { listQuoteCustomerAddresses, updateProject, useListUsers } from '@/api/generated/bemaqui'
import type { ProjectDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormActions, FormError, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { UnsavedChangesGuard } from '@/components/form/UnsavedChangesGuard'
import { FormLayout } from '@/components/layout/form-layout'
import { notifySuccess } from '@/components/ui/messages'
import { Dica } from '@/help/Dica'
import { externalOriginText } from '../contracts/contracts'

/** Editar nome, responsável e obra (COM-05 CA 4); data prometida e valor só por aditivo. */
export function ProjectEditForm({ project, onSaved }: { project: ProjectDetail; onSaved: () => Promise<void> }) {
  const usersList = useListUsers()
  const addresses = useQuery({ queryKey: ['project-addresses', project.partyId], queryFn: () => listQuoteCustomerAddresses(project.partyId) })
  const external = Boolean(project.externalOrigin)
  const initial = { name: project.name, managerUserId: project.managerUserId ?? '', siteAddressId: project.siteAddressId ?? '' }
  const [draft, setDraft] = useState(initial)
  const [error, setError] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const save = async () => {
    try {
      await updateProject(project.id, { name: draft.name.trim(), managerUserId: draft.managerUserId || null, siteAddressId: draft.siteAddressId || null, version: project.version })
      notifySuccess('Projeto salvo')
      await onSaved()
      return true
    } catch (e) {
      setError(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o projeto.', fields: {} })
      return false
    }
  }

  const users = (usersList.data ?? []).filter((u) => u.status !== 'Inactive' || u.id === draft.managerUserId)
  const current = users.some((u) => u.id === draft.managerUserId) || !project.managerUserId ? null : { id: project.managerUserId, name: project.managerName ?? 'Responsável atual' }
  const sites = (addresses.data ?? []).filter((a) => a.kind === 'Site')
  return (
    // Padrão de layout (ADR 0044): coluna de 896 px, grade de 12 trilhas. Nome 8 / Responsável 6 · Obra 6.
    <FormLayout>
    <form noValidate onSubmit={(e) => { e.preventDefault(); void save() }} className="space-y-5">
      <UnsavedChangesGuard when={dirty} onSave={save} />
      <FormError message={error && Object.keys(error.fields).length === 0 ? error.message : undefined} />
      <FormSection title="Dados do projeto" grid="form">
        {/* INT-07b CA 7: o título do projeto de contrato externo vem do aplicativo parceiro; só leitura, com a Dica. */}
        <Field label="Nome" required size="xl" error={error?.fields.name?.[0]}>{(p) => <input {...p} value={draft.name} maxLength={200} readOnly={external} onChange={(e) => setDraft({ ...draft, name: e.target.value })} className={inputClass} />}</Field>
        {external ? <p className="flex items-center text-xs text-muted-foreground">{project.externalOrigin}<Dica nome="Título do contrato externo" texto={externalOriginText(project.externalOrigin)} /></p> : null}
        <Field label="Responsável" size="lg" error={error?.fields.managerUserId?.[0]}>
          {(p) => (
            <select {...p} value={draft.managerUserId} onChange={(e) => setDraft({ ...draft, managerUserId: e.target.value })} className={inputClass}>
              <option value="">Sem responsável</option>
              {current ? <option value={current.id}>{current.name}</option> : null}
              {users.map((u) => <option key={u.id} value={u.id}>{u.name || u.email}</option>)}
            </select>
          )}
        </Field>
        <Field label="Endereço da obra" size="lg" error={error?.fields.siteAddressId?.[0]}>
          {(p) => (
            <select {...p} value={draft.siteAddressId} onChange={(e) => setDraft({ ...draft, siteAddressId: e.target.value })} className={inputClass}>
              <option value="">Sem endereço de obra</option>
              {sites.map((a) => <option key={a.id} value={a.id}>{a.street}, {a.number} — {a.city}/{a.state}</option>)}
            </select>
          )}
        </Field>
      </FormSection>
      <FormActions><button type="submit" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar projeto</button></FormActions>
    </form>
    </FormLayout>
  )
}
