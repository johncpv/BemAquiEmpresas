import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate } from '@tanstack/react-router'
import { useEffect, useRef, useState } from 'react'
import {
  copyChannelListingDraft, getGetChannelListingDraftPreviewQueryKey, getGetChannelListingDraftQueryKey, getListChannelListingDraftsQueryKey, publishChannelListingDraft,
  refreshChannelListingDraftPreview, retryChannelListingDraft, useGetChannelListingDraftPreview,
} from '@/api/generated/bemaqui'
import type { ListingPublishPreviewDto, PublishOptionDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatMoney } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { draftStatusTone, feeLabel, moneyOr, PUBLISH_DICAS, publishPollDelay, twoFactorNeed } from './drafts'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const linkButton = 'inline-flex min-h-11 items-center text-sm font-semibold text-primary'
const input = 'min-h-11 w-40 rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums'

/** A prévia ainda espera a tarifa ou o perfil do canal: a tela pede a leitura (fila) uma vez e confere de novo com espera crescente (publishPollDelay). */
const WAITING_STATES = ['Publishing', 'Checking']

const waiting = (preview: ListingPublishPreviewDto | undefined) => !!preview && (preview.refreshNeeded || WAITING_STATES.includes(preview.status))

/**
 * Seção "Prévia" da ficha (MKT-06d CA 1 a 3, 7, 10, 13 e 15): o que impede publicar, o anúncio como vai ao canal, os tipos de anúncio lado a lado com a tarifa
 * estimada e quanto sobra, e "Publicar no {canal}". Depois de publicar, acompanha: "Publicando", "Conferindo no canal", "Em revisão no canal", "Reprovado pelo
 * canal" (com o motivo e como corrigir) e "Publicado" (com "Ver no canal"). Quanto sobra é estimativa: nada é lançado.
 */
export function DraftPublishSection({ accountId, draftId, title }: { accountId: string; draftId: string; title: string }) {
  const query = useGetChannelListingDraftPreview(accountId, draftId, {
    query: { refetchInterval: (q) => (waiting(q.state.data) ? publishPollDelay(q.state.dataUpdateCount) : false) },
  })
  const preview = query.data
  const asked = useRef(false)
  useEffect(() => {
    if (!preview?.refreshNeeded || asked.current) return
    asked.current = true
    void refreshChannelListingDraftPreview(accountId, draftId).catch(() => undefined)
  }, [preview?.refreshNeeded, accountId, draftId])

  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-6 w-1/2" /><Skeleton className="h-24" /></div>
  if (query.isError || !preview) {
    return <ErrorState title="Não foi possível montar a prévia." message="A ficha continua salva. Tente de novo em alguns minutos." onRetry={() => void query.refetch()} />
  }
  return <PublishBody preview={preview} title={title} />
}

function PublishBody({ preview, title }: { preview: ListingPublishPreviewDto; title: string }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const canPublish = useCan('marketplaces.publish')
  const [busy, setBusy] = useState(false)
  const [code, setCode] = useState('')
  const [askCode, setAskCode] = useState(preview.twoFactorRequired)
  const { accountId, draftId } = preview

  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftPreviewQueryKey(accountId, draftId) })
    await client.invalidateQueries({ queryKey: getGetChannelListingDraftQueryKey(accountId, draftId) })
    await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(accountId) })
  }

  const run = async (action: () => Promise<unknown>, done: string) => {
    setBusy(true)
    try {
      await action()
      notifySuccess(done)
      setCode('')
      await refresh()
    } catch (e) {
      const need = twoFactorNeed(e)
      if (need === 'enroll') notifyError('Para publicar, ative a verificação em duas etapas no seu perfil.')
      else if (need) { setAskCode(true); notifyError(need === 'invalid' ? 'Código inválido ou já usado. Peça um novo.' : 'Confirme com o código do autenticador.') }
      else notifyError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
      if (e instanceof ApiError && e.status === 409) await refresh()
    } finally {
      setBusy(false)
    }
  }

  const publish = () => run(
    () => publishChannelListingDraft(accountId, draftId, { version: preview.version, previewVersion: preview.previewVersion ?? '', code: code || null }),
    'Anúncio enviado ao canal',
  )
  const retry = () => run(() => retryChannelListingDraft(accountId, draftId, { version: preview.version, code: code || null }), 'Publicação de novo na fila')
  const copy = async () => {
    setBusy(true)
    try {
      const created = await copyChannelListingDraft(accountId, draftId)
      notifySuccess('Ficha criada')
      await client.invalidateQueries({ queryKey: getListChannelListingDraftsQueryKey(accountId) })
      void navigate({ to: '/app/canais/fichas/$id', params: { id: created.id }, search: { conta: accountId } as never })
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível criar a ficha. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }

  const editable = preview.status === 'Draft' || preview.status === 'Ready'
  return (
    <div className="space-y-3 text-sm">
      <div aria-live="polite" className="flex flex-wrap items-center gap-2">
        <StatusChip tone={draftStatusTone(preview.status)}>{preview.statusLabel}</StatusChip>
        {preview.status === 'Checking' ? <Dica nome="Conferindo no canal" texto={PUBLISH_DICAS.conferindo} /> : null}
        {preview.status === 'UnderReview' ? <Dica nome="Em revisão no canal" texto={PUBLISH_DICAS.revisao} /> : null}
        {preview.waitingAccount ? <span className="text-muted-foreground">A publicação segue quando a conta voltar a Conectada.</span> : null}
      </div>

      {preview.publishNote ? <p className="rounded-md border border-border bg-muted p-2">{preview.publishNote}</p> : null}

      {preview.status === 'Rejected' && preview.moderationReason ? (
        <div className="space-y-1 rounded-md border border-border border-l-4 border-l-crit p-2">
          <p><span className="font-semibold">Motivo do canal:</span> {preview.moderationReason}</p>
          {preview.moderationRemedy ? <p><span className="font-semibold">Como corrigir:</span> {preview.moderationRemedy}</p> : null}
        </div>
      ) : null}

      {preview.matches.length > 0 ? (
        <div className="space-y-1 rounded-md border border-border border-l-4 border-l-warn p-2">
          <p className="font-semibold">Pode haver anúncio em dobro: confira no canal.</p>
          <ul className="space-y-1">
            {preview.matches.map((m) => (
              <li key={m.externalId} className="tabular-nums">
                {m.url ? <a href={m.url} target="_blank" rel="noopener noreferrer" className={linkButton}>Ver {m.externalId} no canal (abre em outra aba)</a> : m.externalId}
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {editable && preview.blockers.length > 0 ? (
        <div className="space-y-1">
          <p className="font-semibold">Antes de publicar:</p>
          <ul className="list-disc space-y-1 pl-5">{preview.blockers.map((b) => <li key={`${b.code}-${b.message}`}>{b.message}</li>)}</ul>
        </div>
      ) : null}

      <div className="space-y-1">
        <p className="font-semibold">{preview.channelAssignsTitle ? 'O canal monta o título' : (preview.title || title || 'Sem título')}</p>
        <p className="text-muted-foreground">
          {preview.categoryName ?? 'Sem categoria'} · {preview.listingTypeName ?? 'Tipo a escolher'} · <span className="tabular-nums">{preview.pictureCount}</span> {preview.pictureCount === 1 ? 'foto' : 'fotos'}
        </p>
        <p>
          Preço: <span className="font-semibold tabular-nums">{moneyOr(preview.price, 'sem preço na tabela')}</span>
          {preview.minimum !== null && preview.minimum !== undefined ? <> · mínimo <span className="tabular-nums">{formatMoney(preview.minimum)}</span></> : null}
          {' '}· Quantidade: <span className="font-semibold tabular-nums">{preview.quantity}</span>
        </p>
      </div>

      {preview.options.length > 0 ? (
        <ul aria-label="Tipos de anúncio" className="grid gap-2 [grid-template-columns:repeat(auto-fit,minmax(min(100%,12rem),1fr))]">
          {preview.options.map((option) => <OptionCard key={option.listingType} option={option} preview={preview} />)}
        </ul>
      ) : null}
      {preview.taxState === 'Missing' ? <p className="text-muted-foreground">Imposto estimado não informado na conta: o quanto sobra não desconta imposto.</p> : null}

      {preview.warnings.length > 0 ? <ul className="space-y-1 text-muted-foreground">{preview.warnings.map((w) => <li key={w}>{w}</li>)}</ul> : null}

      {canPublish && askCode && (preview.canPublish || preview.canRetry) ? (
        <label className="flex flex-col gap-1 font-semibold">
          Código do autenticador
          <input className={input} inputMode="numeric" autoComplete="one-time-code" value={code} maxLength={8} onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))} />
        </label>
      ) : null}

      <div className="flex flex-wrap items-center gap-2">
        {canPublish && preview.canPublish ? (
          <button type="button" className={primary} disabled={busy || (askCode && code.length < 6)} onClick={() => void publish()}>
            {busy ? 'Publicando…' : `Publicar no ${preview.channelName}`}
          </button>
        ) : null}
        {canPublish && preview.canRetry ? <button type="button" className={primary} disabled={busy || (askCode && code.length < 6)} onClick={() => void retry()}>Tentar de novo</button> : null}
        {preview.canCopy ? <button type="button" className={secondary} disabled={busy} onClick={() => void copy()}>Criar outra ficha a partir desta</button> : null}
        {preview.listingUrl ? <a href={preview.listingUrl} target="_blank" rel="noopener noreferrer" className={linkButton}>Ver no canal (abre em outra aba)</a> : null}
        {preview.status === 'Published' || preview.status === 'UnderReview' ? <Link to="/app/catalogo/produtos" className={linkButton}>Publicar outro produto</Link> : null}
      </div>
    </div>
  )
}

function OptionCard({ option, preview }: { option: PublishOptionDto; preview: ListingPublishPreviewDto }) {
  return (
    <li className={cn('space-y-1 rounded-md border bg-card p-2', option.current ? 'border-primary' : 'border-border')}>
      <div className="flex flex-wrap items-center justify-between gap-1">
        <span className="font-semibold">{option.name}</span>
        {option.current ? <StatusChip tone="info">Desta ficha</StatusChip> : null}
        {option.feeState === 'Estimated' ? <StatusChip tone="neutral">Estimado</StatusChip> : null}
      </div>
      <p className="tabular-nums">{feeLabel(option.fee, option.feeState)}</p>
      {option.tax !== null && option.tax !== undefined ? <p className="tabular-nums">Imposto estimado: {formatMoney(option.tax)}</p> : null}
      <p className="inline-flex items-center tabular-nums">
        {preview.canSeeCost
          ? <>Sobra: {moneyOr(option.leftover, '—')}{option.leftoverPercent !== null && option.leftoverPercent !== undefined ? ` (${option.leftoverPercent.toLocaleString('pt-BR')}%)` : ''}</>
          : 'Sem acesso ao custo'}
        <Dica nome="Quanto sobra" texto={PUBLISH_DICAS.sobra} />
      </p>
    </li>
  )
}
