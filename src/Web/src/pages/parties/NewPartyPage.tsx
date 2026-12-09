import { useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { Controller } from 'react-hook-form'
import { checkPartyDocument, createParty, restoreParty } from '@/api/generated/bemaqui'
import type { PartyRoleKind } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ChipGroup, ToggleGroup } from '@/components/form/choice'
import { Field, FormActions, FormError, FormGridItem, FormSection } from '@/components/form/form'
import { applyServerErrors, inputClass, useZodForm } from '@/components/form/form-utils'
import { CepInput, DocumentInput, PhoneInput } from '@/components/form/inputs'
import { type EmbeddedForm, useEmbeddedForm } from '@/components/form/use-embedded-form'
import { UnsavedChangesGuard } from '@/components/form/UnsavedChangesGuard'
import { FormLayout } from '@/components/layout/form-layout'
import { notifySuccess } from '@/components/ui/messages'
import { documentKind } from '@/lib/masks'
import { Dica } from '@/help/Dica'
import { PageHeading } from '@/shell/PageHeading'
import { DocumentNotice, type ExistingParty } from './DocumentNotice'
import { STATES } from './labels'
import { useRoleOptions } from './role-options'
import { addRoles } from './party-actions'
import { emptyOnly, useCepLookup, useCnpjLookup } from './lookups'
import { emptyParty, newPartySchema, type NewPartyValues, toCreateRequest } from './party-form'
import { ReceitaPanel } from './ReceitaPanel'

/** Terceiro que o formulário devolve: o criado, o existente escolhido ("Usar este cadastro"), o restaurado ou o que ganhou papel. */
export interface PartyChoice {
  id: string
  name: string
  document?: string | null
  /** true só quando o terceiro acabou de ser criado (a página abre a ficha com ?novo=1). */
  created: boolean
}

/**
 * Novo terceiro (CAD-01a CA 2 a 9, molde "cadastro em seções"): o documento vem primeiro e a duplicidade é conferida
 * antes de qualquer outra ação; o papel vem pré-marcado pela tela de origem (?papel=).
 */
export function NewPartyPage() {
  const navigate = useNavigate()
  const search = useSearch({ strict: false }) as Record<string, unknown>
  const roleOptions = useRoleOptions()
  const origin = roleOptions.find((o) => o.value === search.papel)?.value
  // ?nome= (RH-02a "Cadastrar órgão"): a razão social vem sugerida pela tela de origem.
  const suggested = typeof search.nome === 'string' ? search.nome : ''
  // Depois de salvar, a guarda de alteração não salva não vale (o estado ainda não re-renderizou).
  const open = (choice: PartyChoice) =>
    navigate({ to: '/app/cadastros/terceiros/$id', params: { id: choice.id }, search: choice.created ? { novo: '1' } : {}, ignoreBlocker: true } as never)

  return (
    <>
      <PageHeading title="Novo terceiro" description="Cliente, fornecedor, instalador ou transportadora. Um mesmo documento pode ter vários papéis." />
      {/* Padrão de layout (ADR 0044): coluna de 896 px, uma grade de 12 trilhas por seção e a barra de ações presa acima do dock. */}
      <FormLayout>
        <NewPartyForm role={origin} suggestedName={suggested} onDone={open} />
      </FormLayout>
    </>
  )
}

interface NewPartyFormProps {
  role?: PartyRoleKind
  suggestedName?: string
  /** Depois de gravar (ou de escolher o existente): a página abre a ficha; o cadastro rápido seleciona no campo (UX-02). */
  onDone: (party: PartyChoice) => Promise<unknown> | void
  /** Embutido no painel do cadastro rápido (UX-02): sem a guarda e sem as ações próprias. */
  embedded?: EmbeddedForm
}

/** O formulário do novo terceiro, o mesmo na página e no cadastro rápido (UX-02 CA 2): validação e duplicidade num lugar só. */
export function NewPartyForm({ role, suggestedName = '', onDone, embedded }: NewPartyFormProps) {
  const roleOptions = useRoleOptions()
  const form = useZodForm(newPartySchema, { defaultValues: { ...emptyParty(role), legalName: suggestedName.slice(0, 150) } })
  const [kindTouched, setKindTouched] = useState(false)
  const [existing, setExisting] = useState<ExistingParty | null>(null)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const errors = form.formState.errors
  const kind = form.watch('kind')
  const document = form.watch('document')
  const kindLabel = kind === 'PF' ? 'CPF' : 'CNPJ'
  const cnpj = useCnpjLookup()
  // Preenche só o que está vazio (CAD-01b CA 2 e 10); continua tudo editável e nada é gravado até salvar.
  const fill = (incoming: Record<string, string | null | undefined>) => {
    for (const [key, value] of Object.entries(emptyOnly(form.getValues() as unknown as Record<string, string>, incoming))) {
      form.setValue(key as never, value as never, { shouldDirty: true, shouldValidate: form.formState.isSubmitted })
    }
  }
  const cep = useCepLookup((a) => fill({ street: a.street, district: a.district, city: a.city, state: a.state, ibgeCode: a.ibgeCode }))
  const consult = () => (kind === 'PJ' && document.length === 14 ? void cnpj.run(document) : undefined)

  const onDocument = (value: string) => {
    form.setValue('document', value, { shouldDirty: true })
    setExisting(null)
    cnpj.reset()
    const inferred = documentKind(value)
    if (inferred && !kindTouched) form.setValue('kind', inferred)
  }

  // Ao sair do campo: duplicidade primeiro (CA 4), antes da consulta à Receita da CAD-01b.
  const checkDocument = async () => {
    if (!(await form.trigger('document')) || !document) return
    const check = await checkPartyDocument({ document })
    setExisting(check.exists && check.id ? { id: check.id, name: check.name ?? '', deleted: check.deleted, roles: check.roles } : null)
    // MKT-00o (revisão M2): comprador do canal protegido: o servidor só diz que o documento já existe, sem o cadastro.
    if (check.exists && !check.id) form.setError('document', { message: 'Este documento já está cadastrado.' })
    // Sem duplicidade, a consulta à Receita sai sozinha (CAD-01b CA 1); CPF não é consultado (CA 9).
    if (!check.exists && cnpj.state.status === 'idle') consult()
  }

  const create = async (values: NewPartyValues) => {
    try {
      const party = await createParty(toCreateRequest(values))
      setSaved(true)
      notifySuccess('Terceiro salvo')
      await onDone({ id: party.id, name: party.legalName, document: party.document, created: true })
      return true
    } catch (e) {
      if (e instanceof ApiError && (e.code === 'party_exists' || e.code === 'party_deleted') && !e.data.existingId) {
        form.setError('document', { message: e.message })
      } else if (e instanceof ApiError && (e.code === 'party_exists' || e.code === 'party_deleted')) {
        setExisting({ id: String(e.data.existingId), name: String(e.data.existingName ?? ''), deleted: e.code === 'party_deleted', roles: [] })
      } else applyServerErrors(form, e)
      return false
    }
  }
  const submit = form.handleSubmit(async (values) => { await create(values) })
  // O "Salvar" da guarda do painel: true só quando gravou (com erro, o painel fica aberto com as mensagens).
  const save = async () => {
    let ok = false
    await form.handleSubmit(async (values) => { ok = await create(values) })()
    return ok
  }
  useEmbeddedForm(embedded, form.formState.isDirty && !saved, save)

  const act = async (run: () => Promise<{ id: string }>, done: string, name: string) => {
    setBusy(true)
    try {
      const party = await run()
      setSaved(true)
      notifySuccess(done)
      await onDone({ id: party.id, name, created: false })
    } catch (e) {
      applyServerErrors(form, e)
    } finally {
      setBusy(false)
    }
  }

  const text = (name: 'legalName' | 'tradeName' | 'email' | 'street' | 'number' | 'complement' | 'district' | 'city' | 'contactName' | 'contactEmail') => form.register(name)

  return (
    // stopPropagation: no cadastro rápido, o formulário fica num portal dentro de outro formulário, e o submit não pode subir para ele.
    <form id={embedded?.formId ?? 'novo-terceiro'} onSubmit={(e) => { e.stopPropagation(); void submit(e) }} noValidate className="space-y-5">
      {embedded ? null : <UnsavedChangesGuard when={form.formState.isDirty && !saved} onSave={async () => { await submit(); return false }} />}
      <FormError message={errors.root?.server?.message} />

      <FormSection title="Identificação" description="Comece pelo documento: ele define PF ou PJ e confere se o terceiro já existe." grid="form">
        {/* Documento 6 · Tipo 6 / Razão social 8 · Nome fantasia 4 / E-mail 6 · Telefone 3 / Papéis 12 */}
        <Field label="CPF ou CNPJ" size="lg" error={errors.document?.message} hint="Aceita o CNPJ com letras. Em branco, o terceiro fica com o aviso &quot;Sem documento&quot;." dica="Sem documento, o terceiro não recebe nota fiscal nem boleto. Dá para completar depois.">
          {(p) => (
            <div className="flex gap-2">
              <DocumentInput {...p} value={document} onChange={onDocument} onBlur={() => void checkDocument()} />
              {kind === 'PJ' ? (
                <span className="flex shrink-0 items-center gap-1">
                  <button type="button" onClick={consult} disabled={document.length !== 14 || !!existing || cnpj.state.status === 'loading'} className="whitespace-nowrap rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-50">Consultar CNPJ</button>
                  <Dica texto="Busca razão social, nome fantasia e endereço na base pública da Receita. Você confere antes de usar." />
                </span>
              ) : null}
            </div>
          )}
        </Field>
        <FormGridItem className="empty:hidden"><ReceitaPanel state={cnpj.state} onUse={({ data }) => fill({
          legalName: data.legalName, tradeName: data.tradeName, email: data.email, phone: data.phone, zipCode: data.address?.zipCode, street: data.address?.street,
          number: data.address?.number, complement: data.address?.complement, district: data.address?.district, city: data.address?.city, state: data.address?.state, ibgeCode: data.address?.ibgeCode,
        })} /></FormGridItem>
        <FormGridItem size="lg" className="space-y-1">
          <span className="block text-sm font-medium">Tipo</span>
          <Controller control={form.control} name="kind" render={({ field }) => (
            <ToggleGroup label="Tipo de pessoa" value={field.value} onChange={(v) => { setKindTouched(true); field.onChange(v) }} options={[{ value: 'PJ', label: 'Pessoa jurídica' }, { value: 'PF', label: 'Pessoa física' }]} />
          )} />
        </FormGridItem>
        {existing ? (
          <FormGridItem><DocumentNotice existing={existing} wanted={form.watch('roles') as PartyRoleKind[]} kindLabel={kindLabel} busy={busy}
            openLabel={embedded ? 'Usar este cadastro' : undefined}
            onOpen={() => { setSaved(true); void onDone({ id: existing.id, name: existing.name, created: false }) }}
            onAddRoles={(roles) => void act(() => addRoles(existing.id, roles), roles.length > 1 ? 'Papéis adicionados' : 'Papel adicionado', existing.name)}
            onRestore={() => void act(() => restoreParty(existing.id), 'Cadastro restaurado', existing.name)} /></FormGridItem>
        ) : null}
        <Field label={kind === 'PF' ? 'Nome' : 'Razão social'} size="xl" error={errors.legalName?.message} required>
          {(p) => <input {...p} {...text('legalName')} autoComplete="off" className={inputClass} />}
        </Field>
        {kind === 'PJ' ? <Field label="Nome fantasia" size="md" error={errors.tradeName?.message}>{(p) => <input {...p} {...text('tradeName')} className={inputClass} />}</Field> : null}
        <Field label="E-mail" error={errors.email?.message}>{(p) => <input {...p} type="email" {...text('email')} className={inputClass} />}</Field>
        <Field label="Telefone" size="sm" error={errors.phone?.message}>
          {(p) => <Controller control={form.control} name="phone" render={({ field }) => <PhoneInput {...p} value={field.value} onChange={field.onChange} />} />}
        </Field>
        <FormGridItem>
          <Controller control={form.control} name="roles" render={({ field }) => (
            <ChipGroup legend="Papéis" required value={field.value} onChange={field.onChange} error={errors.roles?.message} options={roleOptions} />
          )} />
        </FormGridItem>
      </FormSection>

      <FormSection title="Endereço de cobrança" description="Opcional. Vira o endereço padrão; endereços de entrega e de obra entram na aba Endereços depois de salvar." grid="form">
        {/* CEP 2 · Logradouro 8 · Nº 2 / Complemento 4 · Bairro 3 · Cidade 3 · UF 2 (span: as linhas fecham em 12) */}
        <Field label="CEP" size="sm" span={{ lg: 2 }} error={errors.zipCode?.message} hint={cep.message} hintLive>
          {(p) => <Controller control={form.control} name="zipCode" render={({ field }) => <CepInput {...p} value={field.value} onChange={(v) => { field.onChange(v); void cep.onCep(v) }} />} />}
        </Field>
        <Field label="Logradouro" size="xl" error={errors.street?.message}>{(p) => <input {...p} {...text('street')} className={inputClass} />}</Field>
        <Field label="Número" size="xs" error={errors.number?.message}>{(p) => <input {...p} {...text('number')} className={inputClass} />}</Field>
        <Field label="Complemento" size="md">{(p) => <input {...p} {...text('complement')} className={inputClass} />}</Field>
        <Field label="Bairro" size="md" span={{ lg: 3 }} error={errors.district?.message}>{(p) => <input {...p} {...text('district')} className={inputClass} />}</Field>
        <Field label="Cidade" size="md" span={{ lg: 3 }} error={errors.city?.message}>{(p) => <input {...p} {...text('city')} className={inputClass} />}</Field>
        <Field label="UF" size="xs" error={errors.state?.message}>
          {(p) => (
            <select {...p} {...form.register('state')} className={inputClass}>
              <option value="">Escolha</option>
              {STATES.map((s) => <option key={s} value={s}>{s}</option>)}
            </select>
          )}
        </Field>
      </FormSection>

      <FormSection title="Contato principal" description="Opcional. Recebe a cobrança; outros contatos entram na aba Contatos." grid="form">
        <Field label="Nome do contato" error={errors.contactName?.message}>{(p) => <input {...p} {...text('contactName')} className={inputClass} />}</Field>
        <Field label="E-mail" error={errors.contactEmail?.message}>{(p) => <input {...p} type="email" {...text('contactEmail')} className={inputClass} />}</Field>
        <Field label="Telefone" size="sm" error={errors.contactPhone?.message}>
          {(p) => <Controller control={form.control} name="contactPhone" render={({ field }) => <PhoneInput {...p} value={field.value} onChange={field.onChange} />} />}
        </Field>
      </FormSection>

      {embedded ? null : (
        <FormActions sticky dirty={form.formState.isDirty && !saved}>
          <button type="button" onClick={() => window.history.back()} className="rounded-md border border-border px-3 py-2 text-center text-sm font-semibold">Voltar</button>
          <button type="submit" disabled={form.formState.isSubmitting || busy} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">Salvar terceiro</button>
        </FormActions>
      )}
    </form>
  )
}
