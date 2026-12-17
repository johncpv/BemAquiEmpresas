import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router'
import { useState, type ReactNode } from 'react'
import { closeChannelListingDraft, deleteChannelListingDraft, getGetChannelListingDraftQueryKey, reopenChannelListingDraft, getListChannelListingDraftsQueryKey, saveChannelListingDraft, useGetChannelListingDraft } from '@/api/generated/bemaqui'
import type { ListingDraftDto, ListingDraftIssueDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import {
  CONDITIONS, DRAFT_DICAS, DRAFT_ERROR_MESSAGE, DRAFT_ERROR_TITLE, draftSections, DRAFTS_TAB, draftStatusTone, issuesBySection, issuesLabel, issueTarget, LISTING_TYPES,
  type DraftSectionKey,
} from './drafts'
import { DraftMediaSection } from './ListingDraftMedia'
import { DraftPublishSection } from './ListingDraftPublish'
import { DraftCategorySection, DraftChannelCheck } from './ListingDraftSpecs'
import { DraftVariationsSection } from './ListingDraftVariations'
import { ListingEditPanel } from './ListingEditPanel'
import { useDraftSpecs } from './useDraftSpecs'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-60'
const linkButton = 'inline-flex min-h-11 items-center text-sm font-semibold text-primary'

/**
 * Canais de venda → Ficha do anúncio (MKT-06a CA 15): a ficha em seções, cada uma com o chip de pendências, e a lista "O que falta para publicar" no topo, cada
 * item com a ação que leva ao campo ou à tela certa. A conta vem na busca (`conta`): ficha de outra conta ou empresa responde 404 no servidor (CA 12). No celular
 * as seções viram passos. Preço e quantidade não ficam na ficha (R-11).
 */
export function ListingDraftPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const { conta } = useSearch({ strict: false }) as { conta?: string }
  const query = useGetChannelListingDraft(conta ?? '', id, { query: { enabled: !!conta } })
  if (!conta) return <ErrorState title="Ficha não encontrada." message="Abra a ficha pela aba A publicar, em Anúncios." />
  if (query.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-10 w-2/3" /><Skeleton className="h-24" /><Skeleton className="h-40" /></div>
  if (query.isError || !query.data) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return <ErrorState title={notFound ? 'Ficha não encontrada.' : DRAFT_ERROR_TITLE}
      message={notFound ? 'Ela pode ter sido excluída. Volte à aba A publicar, em Anúncios.' : DRAFT_ERROR_MESSAGE}
      onRetry={notFound ? undefined : () => void query.refetch()} />
  }
  return <DraftForm key={`${query.data.id}-${query.data.version}`} draft={query.data} />
}

interface FormState { title: string; groupName: string; condition: string; warrantyMonths: string; manufacturingDays: string; listingType: string }

function initial(draft: ListingDraftDto): FormState {
  return {
    title: draft.title ?? '', groupName: draft.groupName ?? '', condition: draft.condition, warrantyMonths: draft.warrantyMonths?.toString() ?? '',
    manufacturingDays: draft.manufacturingDays?.toString() ?? '', listingType: draft.listingType ?? '',
  }
}

const whole = (value: string) => (value.trim() === '' ? null : Number.parseInt(value, 10))

function DraftForm({ draft }: { draft: ListingDraftDto }) {
  const canEdit = useCan('marketplaces.edit')
  const editable = canEdit && draft.editable
  const mobile = useMediaQuery(MOBILE)
  const navigate = useNavigate()
  const client = useQueryClient()
  const [form, setForm] = useState<FormState>(() => initial(draft))
  const [saving, setSaving] = useState(false)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [step, setStep] = useState(0)
  const groupTitle = draft.profile?.channelAssignsTitle ?? false
  // MKT-06b: os tipos de anúncio são os que o canal libera para esta conta (lidos pela fila); sem leitura ainda, as opções fixas.
  const specs = useDraftSpecs(draft.accountId, draft.id).data
  const listingTypes = specs?.usesCategories && specs.listingTypes
    ? [{ value: '', label: 'Escolher depois' }, ...specs.listingTypes.map((t) => ({ value: t.id, label: t.note ? `${t.name} — ${t.note}` : t.name }))]
    : LISTING_TYPES
  const sections = issuesBySection(draft.issues)
  const sectionList = draftSections(draft.hasGrade === true)
  const set = (key: keyof FormState) => (value: string) => setForm((f) => ({ ...f, [key]: value }))

  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftQueryKey(draft.accountId, draft.id) })
    await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(draft.accountId) })
  }

  const save = async () => {
    setSaving(true)
    setErrors({})
    try {
      await saveChannelListingDraft(draft.accountId, draft.id, {
        title: form.title, groupName: form.groupName, condition: form.condition, warrantyMonths: whole(form.warrantyMonths), manufacturingDays: whole(form.manufacturingDays),
        listingType: form.listingType || null, description: null, version: draft.version,
      })
      notifySuccess('Ficha salva')
      await refresh()
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fields).length > 0) setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k.charAt(0).toLowerCase() + k.slice(1), v[0] ?? ''])))
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível salvar a ficha. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  const remove = async () => {
    if (!window.confirm('Excluir este rascunho? A ficha sai da lista de anúncios a publicar.')) return
    try {
      await deleteChannelListingDraft(draft.accountId, draft.id, { version: draft.version })
      notifySuccess('Rascunho excluído')
      await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(draft.accountId) })
      void navigate({ to: '/app/canais/anuncios', search: { conta: draft.accountId, vinculo: DRAFTS_TAB } as never })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível excluir o rascunho. Tente de novo.')
    }
  }

  // M3: reprovada pelo canal ou com erro ao publicar tem saída: Corrigir (volta a Rascunho) ou Encerrar (libera o produto para uma ficha nova).
  const stuck = draft.status === 'Rejected' || draft.status === 'Failed'
  const move = async (kind: 'reopen' | 'close') => {
    if (kind === 'close' && !window.confirm('Encerrar esta ficha? Ela sai da lista e o produto fica livre para uma ficha nova.')) return
    try {
      await (kind === 'reopen' ? reopenChannelListingDraft : closeChannelListingDraft)(draft.accountId, draft.id, { version: draft.version })
      notifySuccess(kind === 'reopen' ? 'Ficha de volta ao rascunho' : 'Ficha encerrada')
      await refresh()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    }
  }

  const goToIssue = (issue: ListingDraftIssueDto) => {
    if (issue.action === 'open_channel' && specs?.catalogOnlyUrl) { window.open(specs.catalogOnlyUrl, '_blank', 'noopener,noreferrer'); return }
    const target = issueTarget(issue, draft.product.id, draft.accountId)
    if (target.kind === 'route') { void navigate({ to: target.to, search: target.search as never }); return }
    const index = sectionList.findIndex((s) => s.key === issue.section)
    if (mobile && index >= 0) setStep(index)
    window.setTimeout(() => document.getElementById(`ficha-${target.field}`)?.focus(), 0)
  }

  const blocks: Record<DraftSectionKey, ReactNode> = {
    product: (
      <div className="grid gap-3 sm:grid-cols-2">
        <p className="text-sm">Produto: <Link to="/app/catalogo/produtos/$id" params={{ id: draft.product.id }} className="font-semibold text-primary">{draft.product.code} · {draft.product.name}</Link></p>
        <p className="text-sm">SKU no canal: <span className="font-semibold tabular-nums">{draft.sku}</span></p>
        <p className="text-sm">Marca: {draft.product.brandNone ? 'Sem marca' : (draft.product.brand ?? 'Não informada')}</p>
        <p className="text-sm">Embalagem: {draft.product.package
          ? <span className="tabular-nums">{draft.product.package.weightG} g · {draft.product.package.heightCm} × {draft.product.package.widthCm} × {draft.product.package.lengthCm} cm</span>
          : 'Não informada no produto'}</p>
        {groupTitle ? (
          <Field id="groupName" label={<span className="inline-flex items-center">Nome do grupo<Dica nome="Nome do grupo" texto={DRAFT_DICAS.nomeDoGrupo} /></span>} error={errors.groupName}>
            <input id="ficha-groupName" className={input} value={form.groupName} maxLength={200} disabled={!editable} onChange={(e) => set('groupName')(e.target.value)} />
          </Field>
        ) : (
          <Field id="title" label="Título" error={errors.title}>
            <input id="ficha-title" className={input} value={form.title} maxLength={Math.min(draft.profile?.maxTitleLength ?? 200, 200)} disabled={!editable} onChange={(e) => set('title')(e.target.value)} />
          </Field>
        )}
      </div>
    ),
    variations: draft.hasGrade ? <DraftVariationsSection accountId={draft.accountId} draftId={draft.id} productId={draft.product.id} editable={editable} /> : null,
    category: <DraftCategorySection accountId={draft.accountId} draftId={draft.id} editable={editable} />,
    media: <DraftMediaSection accountId={draft.accountId} draftId={draft.id} productId={draft.product.id} editable={editable}
      onNext={() => { const index = sectionList.findIndex((s) => s.key === 'preview'); if (mobile && index >= 0) setStep(index); else document.getElementById('secao-preview')?.scrollIntoView() }} />,
    terms: (
      <div className="grid gap-3 sm:grid-cols-2">
        <Field id="listingType" label={<span className="inline-flex items-center">Tipo de anúncio<Dica nome="Tipo de anúncio" texto={DRAFT_DICAS.tipoDeAnuncio} /></span>} error={errors.listingType}>
          <select id="ficha-listingType" className={input} value={form.listingType} disabled={!editable} onChange={(e) => set('listingType')(e.target.value)}>
            {listingTypes.map((t) => <option key={t.value} value={t.value}>{t.label}</option>)}
            {form.listingType && !listingTypes.some((t) => t.value === form.listingType) ? <option value={form.listingType}>{form.listingType} (indisponível)</option> : null}
          </select>
        </Field>
        <Field id="condition" label="Condição" error={errors.condition}>
          <select id="ficha-condition" className={input} value={form.condition} disabled={!editable} onChange={(e) => set('condition')(e.target.value)}>
            {CONDITIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
        </Field>
        <Field id="warrantyMonths" label="Garantia (meses)" error={errors.warrantyMonths}>
          <input id="ficha-warrantyMonths" className={`${input} tabular-nums`} inputMode="numeric" value={form.warrantyMonths} disabled={!editable} onChange={(e) => set('warrantyMonths')(e.target.value.replace(/\D/g, ''))} />
        </Field>
        <Field id="manufacturingDays" label="Prazo de fabricação (dias)" error={errors.manufacturingDays}>
          <input id="ficha-manufacturingDays" className={`${input} tabular-nums`} inputMode="numeric" value={form.manufacturingDays} disabled={!editable} onChange={(e) => set('manufacturingDays')(e.target.value.replace(/\D/g, ''))} />
        </Field>
        <div className="sm:col-span-2"><DraftChannelCheck accountId={draft.accountId} draftId={draft.id} editable={editable} /></div>
      </div>
    ),
    preview: <DraftPublishSection accountId={draft.accountId} draftId={draft.id} title={(groupTitle ? form.groupName : form.title) || ''} />,
  }

  const visible = mobile ? [sectionList[step]] : sectionList
  return (
    <>
      <PageHeading title={(groupTitle ? draft.groupName : draft.title) || draft.product.name}
        description={<span className="inline-flex items-center">Ficha do anúncio · {draft.accountName}<Dica nome="Ficha do anúncio" texto={DRAFT_DICAS.ficha} /></span>}
        meta={<span className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
          <StatusChip tone={draftStatusTone(draft.status)}>{draft.statusLabel}</StatusChip>
          {draft.status === 'Ready' ? <Dica nome="Pronta para publicar" texto={DRAFT_DICAS.pronta} /> : null}
          <span className="text-muted-foreground">Atualizada em <span className="tabular-nums">{formatDateTime(draft.updatedAt)}</span></span>
        </span>} />

      {/* MKT-06f: publicada, a ficha mostra o que muda no canal e envia as alterações. */}
      {draft.listingId && draft.status === 'Published' ? <div className="mb-4"><ListingEditPanel accountId={draft.accountId} listingId={draft.listingId} channelName={draft.channelName} /></div> : null}

      <section aria-labelledby="falta-titulo" className="mb-4 space-y-2 rounded-md border border-border bg-card p-3">
        <h2 id="falta-titulo" className="inline-flex items-center text-base font-semibold">O que falta para publicar<Dica nome="Pronta para publicar" texto={DRAFT_DICAS.pronta} /></h2>
        {draft.issues.length === 0
          ? <p className="text-sm">Nada falta. A ficha está pronta para publicar.</p>
          : (
            <ul className="space-y-1">
              {draft.issues.map((issue) => (
                <li key={`${issue.field}-${issue.code}`} className="flex flex-wrap items-center justify-between gap-2 text-sm">
                  <span>{issue.message}</span>
                  <button type="button" className={linkButton} onClick={() => goToIssue(issue)}>{issue.actionLabel}</button>
                </li>
              ))}
            </ul>
          )}
        <p className="text-sm text-muted-foreground">Próximo passo: {draft.nextStep}</p>
      </section>

      {mobile ? <p className="mb-2 text-sm text-muted-foreground">Passo <span className="tabular-nums">{step + 1}</span> de <span className="tabular-nums">{sectionList.length}</span></p> : null}
      <div className="space-y-4">
        {visible.map((section) => (
          <section key={section.key} aria-labelledby={`secao-${section.key}`} className="space-y-3 rounded-md border border-border bg-card p-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h2 id={`secao-${section.key}`} className="text-base font-semibold">{section.label}</h2>
              <StatusChip tone={sections[section.key].length > 0 ? 'warn' : 'ok'}>{issuesLabel(sections[section.key].length)}</StatusChip>
            </div>
            {blocks[section.key]}
          </section>
        ))}
      </div>

      <div className="mt-4 flex flex-wrap items-center gap-2">
        {mobile && step > 0 ? <button type="button" className={secondary} onClick={() => setStep(step - 1)}>Anterior</button> : null}
        {mobile && step < sectionList.length - 1 ? <button type="button" className={secondary} onClick={() => setStep(step + 1)}>Próximo</button> : null}
        {editable ? <button type="button" className={primary} disabled={saving} onClick={() => void save()}>{saving ? 'Salvando…' : 'Salvar ficha'}</button> : null}
        {canEdit && stuck ? <button type="button" className={primary} onClick={() => void move('reopen')}>Corrigir</button> : null}
        {canEdit && stuck ? <button type="button" className={secondary} onClick={() => void move('close')}>Encerrar</button> : null}
        {canEdit && draft.canDelete ? <button type="button" className={secondary} onClick={() => void remove()}>{stuck ? 'Excluir ficha' : 'Excluir rascunho'}</button> : null}
        <Link to="/app/canais/anuncios" search={{ conta: draft.accountId, vinculo: DRAFTS_TAB } as never} className={linkButton}>Voltar aos anúncios a publicar</Link>
      </div>
    </>
  )
}

function Field({ id, label, error, children }: { id: string; label: ReactNode; error?: string; children: ReactNode }) {
  return (
    <label htmlFor={`ficha-${id}`} className="flex flex-col gap-1 text-sm font-semibold">
      {label}
      {children}
      {error ? <span role="alert" className="text-xs font-normal text-crit-ink">{error}</span> : null}
    </label>
  )
}
