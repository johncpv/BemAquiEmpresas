import { Link, useParams } from '@tanstack/react-router'
import { getDownloadAttachmentUrl, useGetChannelPayout } from '@/api/generated/bemaqui'
import type { PayoutDetailDto, PayoutReleaseRow } from '@/api/generated/model'
import { apiDownload } from '@/api/http'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { PayoutConfirmActions } from './ChannelPayoutConfirm'
import { CHOOSE_ACCOUNT_FOR, CONFIRM_DICAS, matchLabel, NO_STATEMENT, PAYOUT_DICAS, PAYOUTS_ERROR, signedMoney, situationLook, TOLERANCE, uploadedSeal } from './payouts'

/**
 * Detalhe do repasse (MKT-00m1 CA 7, 14 e 15): esperado × repassado × diferença, as liberações por pedido, as movimentações sem pedido, o bloco Despesas (só com
 * o Financeiro) e a linha do extrato da conta "Onde o dinheiro cai". MKT-00m2: "Confirmar repasse" e "Desfazer a confirmação" para quem aprova nos canais.
 */
export function ChannelPayoutPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetChannelPayout(id)
  if (query.isPending) return <div className="space-y-3" aria-busy="true" aria-label="Carregando o repasse"><Skeleton className="h-16" /><Skeleton className="h-48" /></div>
  if (query.isError || !query.data) {
    return <ErrorState title={PAYOUTS_ERROR} message="O repasse não existe ou não pôde ser carregado." onRetry={() => void query.refetch()} />
  }
  return <PayoutDetail payout={query.data} />
}

export function PayoutDetail({ payout }: { payout: PayoutDetailDto }) {
  const look = situationLook(payout.situation)
  const seal = uploadedSeal(payout.source, payout.uploadedByName)
  return (
    <>
      <PageHeading title={`Repasse ${payout.number}`}
        description={`${payout.accountName} · ${payout.periodFrom === payout.periodTo ? formatDate(payout.periodTo) : `${formatDate(payout.periodFrom)} a ${formatDate(payout.periodTo)}`}`} />
      <div className="space-y-4">
        <div className="flex flex-wrap items-center gap-2">
          <StatusChip tone={look.tone}>{look.label}</StatusChip>
          {payout.situation === 'NoDifference' ? <Dica nome="Sem diferença" texto={CONFIRM_DICAS.semDiferenca} /> : null}
          {seal ? <span className="inline-flex items-center"><StatusChip tone="neutral">{seal}</StatusChip><Dica nome="Arquivo enviado por" texto={PAYOUT_DICAS.arquivoEnviado} /></span> : null}
          {payout.lateMovements > 0 ? <StatusChip tone="warn">Movimentação depois da confirmação ({payout.lateMovements})</StatusChip> : null}
          <Link to="/app/canais/repasses" className="text-sm font-semibold text-primary">Voltar aos repasses</Link>
        </div>
        <dl className="grid grid-cols-1 gap-3 rounded-md border border-border bg-card p-4 sm:grid-cols-3">
          <div><dt className="text-sm text-muted-foreground">Esperado</dt><dd className="text-lg font-semibold tabular-nums">{formatMoney(payout.expected)}</dd></div>
          <div><dt className="text-sm text-muted-foreground">Repassado</dt><dd className="text-lg font-semibold tabular-nums">{formatMoney(payout.released)}</dd></div>
          <div><dt className="inline-flex items-center text-sm text-muted-foreground">Diferença<Dica nome="Diferença" texto={PAYOUT_DICAS.diferenca} /></dt><dd className="text-lg font-semibold tabular-nums">{signedMoney(payout.difference)}</dd></div>
        </dl>
        <PayoutConfirmActions payout={payout} />
        <p className="inline-flex items-center text-sm text-muted-foreground">{TOLERANCE}: <span className="ml-1 tabular-nums">{formatMoney(payout.tolerancePerOrder)}</span><Dica nome={TOLERANCE} texto={PAYOUT_DICAS.tolerancia} /></p>

        <section aria-label="Pedidos" className="space-y-2">
          <h2 className="font-semibold">Pedidos</h2>
          {payout.orders.length === 0 ? <EmptyState title="Nenhum pedido neste repasse." /> : (
            <ul className="space-y-2">
              {payout.orders.map((o) => (
                <li key={o.externalOrderId} className="rounded-md border border-border bg-card p-3 text-sm">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-semibold tabular-nums">Pedido {o.externalOrderId}</span>
                    <StatusChip tone={o.match === 'Matched' || o.match === 'WithinTolerance' ? 'ok' : o.match === 'Pending' ? 'warn' : 'crit'}>{matchLabel(o.match)}</StatusChip>
                    {o.differenceText ? <span className="tabular-nums">{o.differenceText}</span> : null}
                  </div>
                  <dl className="mt-1 grid grid-cols-3 gap-2">
                    <div><dt className="text-muted-foreground">Esperado</dt><dd className="tabular-nums">{o.expected == null ? '—' : formatMoney(o.expected)}</dd></div>
                    <div><dt className="text-muted-foreground">Repassado</dt><dd className="tabular-nums">{formatMoney(o.released)}</dd></div>
                    <div><dt className="text-muted-foreground">Diferença</dt><dd className="tabular-nums">{o.difference == null ? '—' : signedMoney(o.difference)}</dd></div>
                  </dl>
                  <Releases rows={o.releases} />
                </li>
              ))}
            </ul>
          )}
        </section>

        {payout.withoutOrder.length > 0 ? (
          <section aria-label="Movimentações sem pedido" className="space-y-2">
            <h2 className="font-semibold">Movimentações sem pedido</h2>
            <div className="rounded-md border border-border bg-card p-3 text-sm"><Releases rows={payout.withoutOrder} /></div>
          </section>
        ) : null}

        {payout.expenses ? (
          <section aria-label="Despesas" className="space-y-2">
            <h2 className="font-semibold">Despesas</h2>
            {payout.expenses.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma tarifa neste repasse.</p> : (
              <ul className="divide-y divide-border rounded-md border border-border bg-card text-sm">
                {payout.expenses.map((e) => (
                  <li key={e.feeKind} className="flex flex-wrap items-center justify-between gap-2 p-3">
                    <span>{e.label}</span>
                    {e.ledgerAccountName ? <span>{e.ledgerAccountName}</span> : (
                      <Link to="/app/canais/contas/$id" params={{ id: payout.accountId }} search={{ aba: 'parametros' } as never} className="font-semibold text-primary">{CHOOSE_ACCOUNT_FOR(e.label.toLowerCase())}</Link>
                    )}
                    <span className="font-semibold tabular-nums">{formatMoney(e.amount)}</span>
                  </li>
                ))}
              </ul>
            )}
            <p className="text-sm">
              {payout.statementLine ? <>Extrato: <span className="tabular-nums">{formatDate(payout.statementLine.date)} · {formatMoney(payout.statementLine.amount)}</span>{payout.statementLine.reconciled ? ' (já conciliada)' : ''}</>
                : payout.statementSearched ? NO_STATEMENT : null}
            </p>
          </section>
        ) : null}

        <p className="text-xs text-muted-foreground">
          Importado em {formatDateTime(payout.importedAt)}.
          {payout.attachmentPurgedAt ? ` O relatório do canal foi eliminado em ${formatDateTime(payout.attachmentPurgedAt)} (prazo de guarda do dado do comprador).` : ''}
        </p>
        {payout.fileAttachmentId ? <button type="button" onClick={() => void apiDownload(getDownloadAttachmentUrl(payout.fileAttachmentId as string), `repasse-${payout.number}.csv`)} className="text-sm font-semibold text-primary">Baixar o relatório do canal</button> : null}
      </div>
    </>
  )
}

function Releases({ rows }: { rows: PayoutReleaseRow[] }) {
  return (
    <details className="mt-2">
      <summary className="cursor-pointer text-muted-foreground">Liberações do canal ({rows.length})</summary>
      <ul className="mt-1 space-y-1">
        {rows.map((r) => (
          <li key={r.externalRef} className="flex flex-wrap justify-between gap-2">
            <span>{r.kindLabel}{r.feeKindLabel ? ` · ${r.feeKindLabel}` : ''} · {formatDate(r.releasedOn)}</span>
            <span className="tabular-nums">{signedMoney(r.net)}</span>
          </li>
        ))}
      </ul>
    </details>
  )
}
