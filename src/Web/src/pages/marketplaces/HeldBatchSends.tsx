import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { approveChannelListingBatchSend, getListHeldChannelListingBatchSendsQueryKey, refuseChannelListingBatchSend, useListHeldChannelListingBatchSends } from '@/api/generated/bemaqui'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { BATCH_DICAS } from './batch'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'

/**
 * Lotes de publicação retidos (MKT-06g CA 6): a prévia que quem pediu viu e a de agora, refeita; "Aprovar" publica só as que continuam prontas, dentro dos tetos.
 * Quem pediu não aprova o próprio lote (o servidor recusa com 403).
 */
export function HeldBatchSends({ accountId }: { accountId: string }) {
  const query = useListHeldChannelListingBatchSends(accountId)
  const canApprove = useCan('marketplaces.approve')
  const client = useQueryClient()
  const [message, setMessage] = useState<string | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: getListHeldChannelListingBatchSendsQueryKey(accountId) })
  if (!query.data || query.data.length === 0) return message ? <p role="status" aria-live="polite" className="text-sm">{message}</p> : null
  return (
    <section aria-label="Lotes de publicação retidos" className="space-y-2 rounded-md border border-l-4 border-border border-l-warn bg-card p-3 text-sm">
      <h2 className="inline-flex items-center font-semibold">Lotes retidos para conferência<Dica nome="Retido para conferência" texto={BATCH_DICAS.retido} /></h2>
      <ul className="space-y-3">
        {query.data.map((s) => (
          <li key={s.id} className="space-y-1">
            <p><b>Publicar</b> <span className="tabular-nums">{s.count}</span> fichas · pedido por {s.requestedBy ?? 'alguém'} em <span className="tabular-nums">{formatDateTime(s.requestedAt)}</span></p>
            <p className="text-xs text-muted-foreground">Quem pediu viu: {s.seenPreview}</p>
            <p className="text-xs">Agora: {s.currentPreview}</p>
            <Link to="/app/canais/publicar-varios" search={{ conta: accountId, lote: s.batchId } as never} className="text-xs font-semibold text-primary">Abrir o lote</Link>
            {s.state === 'Expired' ? (
              <p className="inline-flex items-center gap-2 text-xs text-muted-foreground"><StatusChip tone="neutral">Expirado</StatusChip>Ficou mais de 7 dias sem aprovação: peça de novo.</p>
            ) : canApprove ? (
              <div className="flex flex-wrap gap-2">
                <ConfirmDialog verb="Aprovar" done="Lote aprovado" title={`Aprovar a publicação de ${s.currentReady} fichas?`}
                  description="Vão para o canal só as fichas que continuam prontas, dentro dos tetos da conta. O que passar do teto fica para o próximo envio."
                  onConfirm={async () => { const r = await approveChannelListingBatchSend(accountId, s.id, { version: s.version, previewVersion: s.currentPreviewVersion }); setMessage(r.message); await refresh() }}
                  onReload={refresh}
                  trigger={<button type="button" className={secondary}>Aprovar</button>} />
                <ConfirmDialog verb="Descartar" done="Lote descartado" title="Descartar o pedido?" description="Nada é enviado ao canal. As fichas continuam no lote."
                  onConfirm={async () => { const r = await refuseChannelListingBatchSend(accountId, s.id, { version: s.version, previewVersion: null }); setMessage(r.message); await refresh() }}
                  trigger={<button type="button" className={secondary}>Descartar</button>} />
              </div>
            ) : <p className="text-xs text-muted-foreground">Aguardando quem tem Aprovar.</p>}
          </li>
        ))}
      </ul>
      <p role="status" aria-live="polite">{message}</p>
    </section>
  )
}
