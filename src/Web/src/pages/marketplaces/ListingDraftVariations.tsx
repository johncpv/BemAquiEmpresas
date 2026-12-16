import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import {
  getGetChannelListingDraftPreviewQueryKey, getGetChannelListingDraftQueryKey, getGetChannelListingDraftVariationsQueryKey, getListChannelListingDraftsQueryKey,
  linkChannelListingDraftVariations, retryChannelListingDraftVariations, selectChannelListingDraftVariations, useGetChannelListingDraftVariations,
} from '@/api/generated/bemaqui'
import type { DraftVariationDto, ListingDraftVariationsDto, VariationAttributeLinkDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatMoney } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { commonPrice, keepPrice, VARIATION_DICAS, VARIATIONS_EMPTY_TITLE, VARIATIONS_ERROR_MESSAGE, variationChipTone } from './drafts'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm disabled:opacity-60'

type Props = { accountId: string; draftId: string; productId: string; editable: boolean }

/**
 * Seção "Variações" da ficha de pai de grade (MKT-06e CA 1, 2, 5, 8, 10, 11 e 13): as variações com valores, ligação ao canal, estoque publicado, preço, fotos e
 * situação (tabela no desktop, cartão no celular), a escolha das que vão, a ligação dos atributos e valores ao canal, "Publicar só as de R$ X" e, na família
 * publicada em parte, "Tentar de novo só as que faltam".
 */
export function DraftVariationsSection({ accountId, draftId, productId, editable }: Props) {
  const query = useGetChannelListingDraftVariations(accountId, draftId)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-8 w-1/2" /><Skeleton className="h-32" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar as variações" message={VARIATIONS_ERROR_MESSAGE} onRetry={() => void query.refetch()} />
  if (!query.data.variations.some((v) => v.active)) {
    return <EmptyState title={VARIATIONS_EMPTY_TITLE} description="Ative ou crie as variações no produto para publicar." action={<Link to="/app/catalogo/produtos/$id" params={{ id: productId }} className={secondary}>Abrir o produto</Link>} />
  }

  return <VariationsForm key={`${query.data.draftId}-${query.data.version}`} data={query.data} accountId={accountId} editable={editable && query.data.editable} />
}

function VariationsForm({ data, accountId, editable }: { data: ListingDraftVariationsDto; accountId: string; editable: boolean }) {
  const client = useQueryClient()
  const canPublish = useCan('marketplaces.publish')
  const initial = data.variations.filter((v) => v.selected).map((v) => v.productId)
  const [selected, setSelected] = useState<string[]>(initial)
  const [busy, setBusy] = useState(false)
  const changed = [...selected].sort().join() !== [...initial].sort().join()
  const prices = data.variations.filter((v) => selected.includes(v.productId) && v.price != null).map((v) => v.price as number)
  const differs = data.samePriceRequired && new Set(prices).size > 1
  const common = differs ? commonPrice(prices) : null
  const failed = data.variations.some((v) => v.status === 'Failed')

  const run = async (action: () => Promise<unknown>, done: string, fallback: string) => {
    setBusy(true)
    try {
      const result = await action()
      notifySuccess(done)
      if (result && typeof result === 'object' && 'variations' in result) client.setQueryData(getGetChannelListingDraftVariationsQueryKey(accountId, data.draftId), result)
      else await client.invalidateQueries({ queryKey: getGetChannelListingDraftVariationsQueryKey(accountId, data.draftId) })
      await client.invalidateQueries({ queryKey: getGetChannelListingDraftQueryKey(accountId, data.draftId) })
      await client.invalidateQueries({ queryKey: getGetChannelListingDraftPreviewQueryKey(accountId, data.draftId) })
      await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(accountId) })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : fallback)
    } finally {
      setBusy(false)
    }
  }

  const save = (ids: string[]) => run(() => selectChannelListingDraftVariations(accountId, data.draftId, { productIds: ids, version: data.version }),
    'Variações salvas', 'Não foi possível salvar as variações. Tente de novo.')
  const linkAttribute = (name: string, attributeId: string) => run(() => linkChannelListingDraftVariations(accountId, data.draftId,
    { attributes: [{ name, attributeId }], values: [], version: data.version }), 'Atributo ligado ao canal', 'Não foi possível ligar o atributo. Tente de novo.')
  const linkValue = (name: string, value: string, valueId: string) => run(() => linkChannelListingDraftVariations(accountId, data.draftId,
    { attributes: [], values: [{ name, value, valueId, text: null }], version: data.version }), 'Valor ligado ao canal', 'Não foi possível ligar o valor. Tente de novo.')
  const retry = () => run(() => retryChannelListingDraftVariations(accountId, data.draftId, { version: data.version }),
    'As que faltam voltaram para a fila', 'Não foi possível tentar de novo. Tente em alguns minutos.')
  const toggle = (id: string) => setSelected((current) => current.includes(id) ? current.filter((x) => x !== id) : [...current, id])

  return (
    <div id="ficha-variations" tabIndex={-1} className="space-y-3">
      <p className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
        {data.shape === 'ListingPerVariation'
          ? <span className="inline-flex items-center">Formato da conta: família de anúncios<Dica nome="Família de anúncios" texto={VARIATION_DICAS.familia} /></span>
          : <span>Formato da conta: anúncio com variações</span>}
        {data.samePriceRequired ? <span className="inline-flex items-center">Mesmo preço para todas<Dica nome="Mesmo preço para todas" texto={VARIATION_DICAS.mesmoPreco} /></span> : null}
        {data.maxVariations ? <span className="text-muted-foreground">Até <span className="tabular-nums">{data.maxVariations}</span> no canal</span> : null}
        {data.progress ? <StatusChip tone="info">{data.progress}</StatusChip> : null}
      </p>

      {data.checkLinks ? <AttributeLinks attributes={data.attributes} options={data.channelAttributes} editable={editable && !busy} onLink={linkAttribute} /> : null}

      <table className="hidden w-full text-sm md:table">
        <thead className="text-left text-muted-foreground">
          <tr>{editable ? <th className="py-1 pr-2"><span className="sr-only">Marcar</span></th> : null}<th className="py-1 pr-2">Variação</th><th className="py-1 pr-2">No canal</th>
            <th className="py-1 pr-2 text-right">Estoque</th><th className="py-1 pr-2 text-right">Preço</th><th className="py-1 pr-2 text-right">Fotos</th><th className="py-1">Situação</th></tr>
        </thead>
        <tbody>
          {data.variations.map((v) => (
            <tr key={v.productId} className="border-t border-border align-top">
              {editable ? <td className="py-2 pr-2"><input type="checkbox" aria-label={`Publicar ${v.label}`} className="size-5" checked={selected.includes(v.productId)} onChange={() => toggle(v.productId)} /></td> : null}
              <td className="py-2 pr-2"><span className="font-semibold">{v.label}</span> <span className="tabular-nums text-muted-foreground">{v.code}</span></td>
              <td className="py-2 pr-2"><Values variation={v} attributes={data.attributes} editable={editable && !busy} onLink={linkValue} /></td>
              <td className="py-2 pr-2 text-right tabular-nums">{v.publishedStock ?? '—'}</td>
              <td className="py-2 pr-2 text-right tabular-nums">{v.price != null ? formatMoney(v.price) : '—'}</td>
              <td className="py-2 pr-2 text-right tabular-nums">{v.pictures ?? '—'}</td>
              <td className="py-2"><Situation variation={v} /></td>
            </tr>
          ))}
        </tbody>
      </table>

      <ul className="space-y-2 md:hidden">
        {data.variations.map((v) => (
          <li key={v.productId} className="space-y-1 rounded-md border border-border p-3">
            <div className="flex items-center justify-between gap-2">
              {editable
                ? <label className="inline-flex min-h-11 items-center gap-2 font-semibold"><input type="checkbox" className="size-5" checked={selected.includes(v.productId)} onChange={() => toggle(v.productId)} />{v.label}</label>
                : <span className="font-semibold">{v.label}</span>}
              <span className="tabular-nums text-muted-foreground">{v.code}</span>
            </div>
            <p className="text-sm">Estoque <span className="tabular-nums">{v.publishedStock ?? '—'}</span> · Preço <span className="tabular-nums">{v.price != null ? formatMoney(v.price) : '—'}</span>
              {' '}· Fotos <span className="tabular-nums">{v.pictures ?? '—'}</span></p>
            <Values variation={v} attributes={data.attributes} editable={editable && !busy} onLink={linkValue} />
            <Situation variation={v} />
          </li>
        ))}
      </ul>

      <div className="flex flex-wrap items-center gap-2">
        {editable ? <button type="button" className={primary} disabled={busy || !changed} onClick={() => void save(selected)}>Salvar variações</button> : null}
        {editable && common != null
          ? <button type="button" className={secondary} disabled={busy} onClick={() => void save(keepPrice(data.variations.map((v) => ({ ...v, selected: selected.includes(v.productId) })), common))}>
            Publicar só as de {formatMoney(common)}</button>
          : null}
        {canPublish && failed && data.progress ? <button type="button" className={primary} disabled={busy} onClick={() => void retry()}>Tentar de novo só as que faltam</button> : null}
      </div>
      {differs ? <p className="text-sm text-muted-foreground">Ou ajuste a tabela de preço da conta para todas terem o mesmo preço.</p> : null}
      {data.nextStep ? <p className="text-sm text-muted-foreground">Próximo passo: {data.nextStep}</p> : null}
    </div>
  )
}

function AttributeLinks({ attributes, options, editable, onLink }: {
  attributes: VariationAttributeLinkDto[]; options: { id: string; name: string }[]; editable: boolean; onLink: (name: string, attributeId: string) => void
}) {
  return (
    <div className="grid gap-2 sm:grid-cols-2">
      {attributes.map((a) => (
        <label key={a.name} className="space-y-1 text-sm">
          <span className="font-semibold">{a.name} no canal</span>
          <select className={input} value={a.attributeId ?? ''} disabled={!editable} onChange={(e) => { if (e.target.value) onLink(a.name, e.target.value) }}>
            <option value="">Escolher o atributo do canal</option>
            {options.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
          </select>
        </label>
      ))}
    </div>
  )
}

function Values({ variation, attributes, editable, onLink }: {
  variation: DraftVariationDto; attributes: VariationAttributeLinkDto[]; editable: boolean; onLink: (name: string, value: string, valueId: string) => void
}) {
  return (
    <ul className="space-y-1">
      {variation.values.map((v) => {
        const attribute = attributes.find((a) => a.name === v.name)
        return (
          <li key={v.name} className="text-sm">
            <span className="text-muted-foreground">{v.name}:</span> {v.channelValue ?? v.value}
            {v.problem ? <span className="block text-crit-ink">{v.problem}</span> : null}
            {v.problem && editable && attribute && attribute.values.length > 0 ? (
              <select aria-label={`Valor do canal para ${v.value}`} className={input} defaultValue="" onChange={(e) => { if (e.target.value) onLink(v.name, v.value, e.target.value) }}>
                <option value="">Escolher um valor</option>
                {attribute.values.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
              </select>
            ) : null}
          </li>
        )
      })}
    </ul>
  )
}

function Situation({ variation }: { variation: DraftVariationDto }) {
  return (
    <div className="space-y-1 text-sm">
      <StatusChip tone={variationChipTone(variation.status)}>{variation.statusLabel}</StatusChip>
      {variation.reason ? <p className="text-muted-foreground">{variation.reason}</p> : null}
      {variation.note ? <p className="text-muted-foreground">{variation.note}</p> : null}
      {variation.suggestion ? <p>{variation.suggestion}{variation.suggestionAction ? <span className="font-semibold"> · {variation.suggestionAction} (pela edição do anúncio)</span> : null}</p> : null}
    </div>
  )
}
