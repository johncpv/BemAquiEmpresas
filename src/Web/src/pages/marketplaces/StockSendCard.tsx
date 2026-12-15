import { Link } from '@tanstack/react-router'
import { useGetChannelStockSendSummary } from '@/api/generated/bemaqui'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { latencyPhrase, SEND, SEND_DICAS } from './stock'

const primary = 'inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

/**
 * Cartão "Retidos (N)" e o tempo do envio de estoque na visão geral (MKT-00g2 CA 8 e 21): "Conferir" para quem aprova; os demais leem "Aguarda aprovação de quem
 * administra". Sem conta com "Enviar estoque" ligada, o cartão não aparece.
 */
export function StockSendCard() {
  const query = useGetChannelStockSendSummary()
  if (query.isPending) return <Skeleton className="mb-4 h-20" />
  if (query.isError || !query.data) {
    return <ErrorState className="mb-4" title="Não foi possível carregar o envio de estoque" message="Tente de novo em instantes." onRetry={() => void query.refetch()} />
  }
  const { held, canApprove, accounts } = query.data
  if (accounts.length === 0) return null
  return (
    <section aria-label="Envio de estoque" className={`mb-4 space-y-2 rounded-md border border-border bg-card p-3 ${held > 0 ? 'border-l-4 border-l-warn' : ''}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="inline-flex items-center font-semibold">{SEND.heldTitle} (<span className="tabular-nums">{held}</span>)<Dica nome="Retido" texto={SEND_DICAS.retido} /></h2>
        {held > 0 ? (canApprove
          ? <Link to="/app/canais/retidos" className={primary}>{SEND.check}</Link>
          : <span className="text-sm text-muted-foreground">{SEND.heldWaiting}</span>) : null}
      </div>
      {held === 0 ? <p className="text-sm text-muted-foreground">{SEND.heldEmpty}</p> : null}
      <ul className="space-y-1 text-sm">
        {accounts.map((a) => (
          <li key={a.accountId} className="flex flex-wrap gap-x-2">
            <span className="font-semibold">{a.name}</span>
            <span className={a.late ? 'text-warn-ink' : 'text-muted-foreground'}>{a.late ? SEND.late : latencyPhrase(a.latencySeconds) ?? 'Nenhum envio de estoque na última hora'}</span>
          </li>
        ))}
      </ul>
    </section>
  )
}
