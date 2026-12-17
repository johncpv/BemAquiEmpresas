import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  adoptChannelListing, getGetChannelListingAdoptionQueryKey, getGetChannelListingEditQueryKey, getGetChannelListingQueryKey, readChannelListingForAdoption,
  useGetChannelListingAdoption,
} from '@/api/generated/bemaqui'
import type { AdoptionPreviewDto, ListingAdoptionDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatMoney } from '@/lib/format'
import { ADOPT, ADOPTED, ADOPTION_DICAS, BELOW_MINIMUM, FROM_CHANNEL, adoptionStateLabel, isReading, picturesPhrase, pricePhrase } from './adoption'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const linkClass = 'inline-flex min-h-11 items-center font-semibold text-primary'

/**
 * "Adotar anúncio" (MKT-06i CA 1, 2, 3, 11, 12 e 16) no detalhe do anúncio importado: a leitura pela fila (só leitura), a prévia do que vira a ficha, o preço no
 * canal e pelo sistema, a confirmação ("O anúncio no canal não muda agora") e, adotado, o próximo passo e "Desfazer adoção". Sem vínculo, leva a "Vincular".
 */
export function ListingAdoptionPanel({ accountId, listingId }: { accountId: string; listingId: string }) {
  const query = useGetChannelListingAdoption(accountId, listingId, {
    query: { refetchInterval: (q) => (isReading(q.state.data?.state) ? 3000 : false) },
  })
  const client = useQueryClient()
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetChannelListingAdoptionQueryKey(accountId, listingId) })
    await client.invalidateQueries({ queryKey: getGetChannelListingEditQueryKey(accountId, listingId) })
    await client.invalidateQueries({ queryKey: getGetChannelListingQueryKey(accountId, listingId) })
  }
  if (query.isPending) return <div aria-busy="true"><Skeleton className="h-20" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title="Não foi possível carregar a adoção do anúncio." message="Tente de novo; se continuar, veja a Saúde da integração." onRetry={() => void query.refetch()} />
  }
  const adoption = query.data
  if (!adoption.supported) return null
  const read = async () => {
    setBusy(true)
    setMessage(null)
    try {
      await readChannelListingForAdoption(accountId, listingId)
      setMessage('Leitura do anúncio pedida: a prévia aparece quando o canal responder.')
      await refresh()
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível pedir a leitura. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  if (adoption.state === 'Adopted' && adoption.draftId) return <AdoptedBlock accountId={accountId} adoption={adoption} />
  if (!adoption.eligible) {
    if (!adoption.needsLink) return null
    return (
      <section aria-label={ADOPT} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
        <p className="inline-flex items-center font-semibold">{ADOPT}<Dica nome={ADOPT} texto={ADOPTION_DICAS.adotar} /></p>
        <p>{adoption.refusal}</p>
        <Link to="/app/canais/anuncios" search={{ conta: accountId, vinculo: 'unlinked' } as never} className={linkClass}>Vincular</Link>
      </section>
    )
  }
  const stateLabel = adoptionStateLabel(adoption.state)
  const price = adoption.price
  const priceText = price ? pricePhrase(price.channelPrice, price.systemPrice, formatMoney) : null
  return (
    <section aria-label={ADOPT} className="space-y-3 rounded-md border border-border bg-card p-3 text-sm">
      <h2 className="inline-flex items-center font-semibold">{ADOPT}<Dica nome={ADOPT} texto={ADOPTION_DICAS.adotar} /></h2>
      <p className="text-muted-foreground">Feito no canal: adote para editar o conteúdo por aqui. Adotar não muda nada no canal.</p>
      {priceText ? <p className="tabular-nums">{priceText}</p> : null}
      {price?.belowMinimum ? (
        <p className="inline-flex flex-wrap items-center gap-2"><StatusChip tone="warn">{BELOW_MINIMUM}</StatusChip>{price.belowMinimum}<Dica nome={BELOW_MINIMUM} texto={ADOPTION_DICAS.abaixoDoMinimo} /></p>
      ) : null}
      {adoption.reason ? <p className="text-crit">{adoption.reason}</p> : null}
      {stateLabel && adoption.state !== 'NotAdopted' ? <p className="text-muted-foreground">{stateLabel}</p> : null}
      {adoption.state === 'Ready' && adoption.preview ? <AdoptionPreview preview={adoption.preview} /> : null}
      {adoption.canEdit ? (
        <div className="flex flex-wrap gap-2">
          {adoption.state === 'Ready' && adoption.adoptionId ? (
            <ConfirmDialog verb={ADOPT} done="Anúncio adotado" title="Adotar este anúncio?" description={adoption.confirm}
              onConfirm={async () => {
                await adoptChannelListing(accountId, listingId, { adoptionId: adoption.adoptionId!, version: adoption.version ?? 0 })
                setMessage('Anúncio adotado: agora você edita por aqui.')
                await refresh()
              }}
              trigger={<button type="button" className={primary} disabled={busy}>{ADOPT}</button>} />
          ) : null}
          {isReading(adoption.state) ? null : (
            <button type="button" className={adoption.state === 'Ready' ? secondary : primary} disabled={busy} onClick={() => void read()}>
              {adoption.state === 'Ready' ? 'Ler de novo' : adoption.state === 'NotAdopted' ? 'Tentar de novo' : ADOPT}
            </button>
          )}
        </div>
      ) : null}
      <p role="status" aria-live="polite">{message}</p>
    </section>
  )
}

/** A prévia do que foi lido do canal (CA 2): título (ou nome do grupo), categoria, tipo, condição, fotos por referência, ficha técnica e descrição. */
export function AdoptionPreview({ preview }: { preview: AdoptionPreviewDto }) {
  return (
    <div className="space-y-2 rounded-md border border-border p-3">
      <dl className="grid gap-x-4 gap-y-1 sm:grid-cols-[max-content_1fr]">
        <dt className="font-semibold">{preview.groupTitle ? 'Nome do grupo' : 'Título'}</dt><dd>{preview.title ?? '—'}</dd>
        <dt className="font-semibold">Categoria</dt><dd>{preview.categoryName ?? preview.categoryId ?? '—'}</dd>
        <dt className="font-semibold">Tipo de anúncio</dt><dd>{preview.listingType ?? '—'}</dd>
        <dt className="font-semibold">Condição</dt><dd>{preview.condition}</dd>
        <dt className="font-semibold">Fotos</dt><dd>{picturesPhrase(preview.pictures)}</dd>
      </dl>
      {preview.attributes.length > 0 ? (
        <div>
          <p className="inline-flex items-center font-semibold">Ficha técnica<Dica nome={FROM_CHANNEL} texto={ADOPTION_DICAS.doCanal} /></p>
          <ul className="space-y-0.5">
            {preview.attributes.map((a) => (
              <li key={a.attributeId} className="flex flex-wrap items-center gap-2">
                <span>{a.name}: {a.value}</span><StatusChip tone="info">{a.origin}</StatusChip>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
      {preview.description ? <p className="line-clamp-4 whitespace-pre-line text-muted-foreground">{preview.description}</p> : null}
      {preview.notes.length > 0 ? <ul className="space-y-0.5">{preview.notes.map((n) => <li key={n} className="text-warn-ink">{n}</li>)}</ul> : null}
    </div>
  )
}

/** Adotado (CA 3): o chip e o próximo passo ("Editar a ficha"); "Desfazer adoção" fica no bloco "O que muda no canal". */
function AdoptedBlock({ accountId, adoption }: { accountId: string; adoption: ListingAdoptionDto }) {
  return (
    <section aria-label={ADOPTED} className="flex flex-wrap items-center gap-2 rounded-md border border-border bg-card p-3 text-sm">
      <StatusChip tone="ok">{ADOPTED}</StatusChip>
      <span>Agora você edita o conteúdo por aqui.</span>
      <Link to="/app/canais/fichas/$id" params={{ id: adoption.draftId! }} search={{ conta: accountId } as never} className={linkClass}>Editar a ficha</Link>
    </section>
  )
}
