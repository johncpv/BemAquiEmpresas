import { Link } from '@tanstack/react-router'
import { useListChannelListingDrafts } from '@/api/generated/bemaqui'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { HeldBatchSends } from './HeldBatchSends'
import { DRAFT_DICAS, DRAFT_ERROR_MESSAGE, draftStatusTone, draftStripe, EMPTY_DRAFTS_TITLE, issuesLabel, listingTypeLabel } from './drafts'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'

/**
 * Aba "A publicar" de Anúncios (MKT-06a CA 15): as fichas da conta, cada uma com a situação e as pendências, e "Novo anúncio". Só aparece quando a conta publica
 * pelo sistema (o conector tem a capacidade de publicar).
 */
export function DraftsView({ accountId }: { accountId: string }) {
  const query = useListChannelListingDrafts(accountId)
  const canEdit = useCan('marketplaces.edit')
  const newDraft = canEdit ? <Link to="/app/catalogo/produtos" className={primary}>Escolher produto</Link> : undefined
  const many = canEdit ? <Link to="/app/canais/publicar-varios" search={{ conta: accountId } as never} className={secondary}>Publicar vários</Link> : null

  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-14" /><Skeleton className="h-14" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar os anúncios a publicar." message={DRAFT_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
  if (query.data.length === 0) {
    return <><HeldBatchSends accountId={accountId} /><EmptyState title={EMPTY_DRAFTS_TITLE} description='No cadastro do produto, use "Publicar este produto" (a ficha nasce preenchida) ou "Publicar vários" para muitos de uma vez.' action={<div className="flex flex-wrap justify-center gap-2">{newDraft}{many}</div>} /></>
  }
  return (
    <section aria-label="Anúncios a publicar" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="inline-flex items-center text-sm text-muted-foreground">Fichas desta conta: antes de publicar e acompanhando a publicação.<Dica nome="Ficha do anúncio" texto={DRAFT_DICAS.ficha} /></p>
        {canEdit ? <div className="flex flex-wrap gap-2">{many}<Link to="/app/canais/anuncios/novo" search={{ conta: accountId } as never} className={secondary}>Novo anúncio</Link></div> : null}
      </div>
      <HeldBatchSends accountId={accountId} />
      <ul className="divide-y divide-border rounded-md border border-border bg-card">
        {query.data.map((draft) => (
          <li key={draft.id} className={`flex flex-wrap items-center justify-between gap-2 px-3 py-2 ${draftStripe(draft.status)}`}>
            <div className="min-w-0">
              <Link to="/app/canais/fichas/$id" params={{ id: draft.id }} search={{ conta: accountId } as never} className="font-semibold text-primary">
                {draft.title || draft.productName}
              </Link>
              <p className="text-xs text-muted-foreground">
                {draft.productCode} · {listingTypeLabel(draft.listingType)} · atualizada em <span className="tabular-nums">{formatDateTime(draft.updatedAt)}</span>
              </p>
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <StatusChip tone={draftStatusTone(draft.status)}>{draft.statusLabel}</StatusChip>
              {draft.status === 'Draft' ? <StatusChip tone="warn">{issuesLabel(draft.issueCount)}</StatusChip> : null}
            </div>
          </li>
        ))}
      </ul>
    </section>
  )
}
