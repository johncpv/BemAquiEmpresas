import { Link, useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { createChannelListingDraft, useListChannelAccounts } from '@/api/generated/bemaqui'
import type { ChannelAccountSummary } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { accountTitle } from './channels'
import { DRAFT_DICAS, listingTypeLabel } from './drafts'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm'

/** O que o servidor respondeu ao criar e a tela precisa perguntar (CA 4 e 5). */
export type CreateConflict =
  | { kind: 'exists'; draftId: string; message: string }
  | { kind: 'otherType'; draftId: string; listingType: string; message: string }
  | { kind: 'linked'; listingId: string; message: string }

/** Lê o 409 da criação: `draft_exists`, `other_type_exists` ou `already_linked`; outro erro, nulo. */
export function readConflict(error: unknown): CreateConflict | null {
  if (!(error instanceof ApiError) || error.status !== 409) return null
  const text = (key: string) => (typeof error.data[key] === 'string' ? (error.data[key] as string) : '')
  if (error.code === 'draft_exists') return { kind: 'exists', draftId: text('draftId'), message: error.message }
  if (error.code === 'other_type_exists') return { kind: 'otherType', draftId: text('draftId'), listingType: text('listingType'), message: error.message }
  if (error.code === 'already_linked') return { kind: 'linked', listingId: text('listingId'), message: error.message }
  return null
}

/**
 * Canais de venda → Novo anúncio (MKT-06a CA 3 a 5): escolhe a conta que publica e cria a ficha do produto (vindo de "Publicar este produto" no cadastro ou de
 * "Novo anúncio" na aba A publicar). Ficha que já existe, outro tipo de anúncio e produto já vinculado viram pergunta explícita; nada é criado sem confirmação.
 */
export function ListingDraftNewPage() {
  const search = useSearch({ strict: false }) as { produto?: string; conta?: string }
  const accounts = useListChannelAccounts()
  const canEdit = useCan('marketplaces.edit')
  if (accounts.isPending) return <><PageHeading title="Novo anúncio" /><div className="space-y-2" aria-busy="true"><Skeleton className="h-12" /><Skeleton className="h-24" /></div></>
  if (accounts.isError || !accounts.data) return <><PageHeading title="Novo anúncio" /><ErrorState title="Não foi possível carregar as contas." message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void accounts.refetch()} /></>
  const publishers = accounts.data.filter((a) => a.canPublish && a.status === 'Connected')
  if (!canEdit) return <><PageHeading title="Novo anúncio" /><EmptyState title="Você pode ver os anúncios, mas não criar." description="Peça a quem administra o sistema a permissão de editar os canais de venda." /></>
  if (publishers.length === 0) {
    return (
      <>
        <PageHeading title="Novo anúncio" />
        <EmptyState title="Nenhuma conta conectada publica anúncio pelo sistema ainda." description="Conecte uma conta de um canal que publica pelo sistema. Enquanto isso, crie o anúncio no próprio canal e vincule na tela de Anúncios."
          action={<Link to="/app/canais/contas" className={secondary}>Ver contas</Link>} />
      </>
    )
  }
  if (!search.produto) {
    return (
      <>
        <PageHeading title="Novo anúncio" />
        <EmptyState title="Escolha um produto para começar." description='Abra o produto no cadastro e use "Publicar este produto".'
          action={<Link to="/app/catalogo/produtos" className={secondary}>Escolher produto</Link>} />
      </>
    )
  }
  return <CreateDraft productId={search.produto} accounts={publishers} preferred={search.conta} />
}

function CreateDraft({ productId, accounts, preferred }: { productId: string; accounts: ChannelAccountSummary[]; preferred?: string }) {
  const navigate = useNavigate()
  const [accountId, setAccountId] = useState(accounts.find((a) => a.id === preferred)?.id ?? accounts[0].id)
  const [busy, setBusy] = useState(false)
  const [conflict, setConflict] = useState<CreateConflict | null>(null)
  const [confirmed, setConfirmed] = useState({ otherType: false, linked: false })

  const openDraft = (id: string, conta: string) => void navigate({ to: '/app/canais/fichas/$id', params: { id }, search: { conta } as never })

  const create = async (next: { otherType: boolean; linked: boolean }) => {
    setBusy(true)
    try {
      const draft = await createChannelListingDraft(accountId, { productId, confirmOtherType: next.otherType, confirmDespiteLinked: next.linked })
      notifySuccess('Ficha criada')
      openDraft(draft.id, accountId)
    } catch (e) {
      const found = readConflict(e)
      if (found) setConflict(found)
      else notifyError(e instanceof ApiError ? e.message : 'Não foi possível criar a ficha. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }

  const confirmAndCreate = (key: 'otherType' | 'linked') => {
    const next = { ...confirmed, [key]: true }
    setConfirmed(next)
    setConflict(null)
    void create(next)
  }

  return (
    <>
      <PageHeading title="Novo anúncio" description={<span className="inline-flex items-center">A ficha nasce preenchida com o cadastro do produto.<Dica nome="Ficha do anúncio" texto={DRAFT_DICAS.ficha} /></span>} />
      <div className="max-w-md space-y-3">
        {accounts.length > 1 ? (
          <label className="flex flex-col gap-1 text-sm font-semibold">
            Conta
            <select className={input} value={accountId} onChange={(e) => { setAccountId(e.target.value); setConflict(null); setConfirmed({ otherType: false, linked: false }) }}>
              {accounts.map((a) => <option key={a.id} value={a.id}>{accountTitle(a)}</option>)}
            </select>
          </label>
        ) : <p className="text-sm">Conta: <span className="font-semibold">{accountTitle(accounts[0])}</span></p>}

        {conflict?.kind === 'exists' ? (
          <div role="status" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
            <p>{conflict.message}</p>
            <button type="button" className={primary} onClick={() => openDraft(conflict.draftId, accountId)}>Abrir a ficha existente</button>
          </div>
        ) : null}
        {conflict?.kind === 'otherType' ? (
          <div role="status" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
            <p>Já existe um anúncio {listingTypeLabel(conflict.listingType)} deste produto. Publicar também com outro tipo de anúncio?</p>
            <div className="flex flex-wrap gap-2">
              <button type="button" className={primary} disabled={busy} onClick={() => confirmAndCreate('otherType')}>Publicar também</button>
              <button type="button" className={secondary} onClick={() => openDraft(conflict.draftId, accountId)}>Abrir a ficha existente</button>
            </div>
          </div>
        ) : null}
        {conflict?.kind === 'linked' ? (
          <div role="status" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
            <p>{conflict.message}</p>
            <div className="flex flex-wrap gap-2">
              <Link to="/app/canais/anuncios/$id" params={{ id: conflict.listingId }} search={{ conta: accountId } as never} className={secondary}>Ver anúncio</Link>
              <button type="button" className={primary} disabled={busy} onClick={() => confirmAndCreate('linked')}>Publicar outro mesmo assim</button>
            </div>
          </div>
        ) : null}

        {conflict ? null : <button type="button" className={primary} disabled={busy} onClick={() => void create(confirmed)}>{busy ? 'Criando…' : 'Criar a ficha'}</button>}
      </div>
    </>
  )
}
