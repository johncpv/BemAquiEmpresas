import { Link } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  getGetSubscriptionBillingSettingsQueryKey, getGetSubscriptionBillingSummaryQueryKey, getListSubscriptionInvoicesQueryKey, retrySubscriptionInvoiceBilling,
  sendSubscriptionInvoiceWithoutSlip, updateSubscriptionBillingSettings, useGetSubscriptionBillingSettings, useGetSubscriptionBillingSummary, useListSubscriptionInvoices,
} from '@/api/generated/bemaqui'
import type { SubscriptionInvoiceRow } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { actionsOf, chipOf, competenceLabel, DICAS, monthToCompetence } from './subscription-invoices'

/**
 * Financeiro → Cobranças de assinaturas (REC-01b): a mensalidade de cada competência, com o título, o boleto e o motivo quando ficou sem boleto.
 * "Tentar de novo", "Emitir boleto" (cobrança automática desligada) e "Enviar sem boleto" (com confirmação, depois das tentativas) com finance.edit;
 * parâmetros na mesma tela.
 */
export function SubscriptionInvoicesPage() {
  const [month, setMonth] = useState('')
  const [pendingOnly, setPendingOnly] = useState(false)
  const [page, setPage] = useState(1)
  const params = { competence: monthToCompetence(month), pendingOnly: pendingOnly || undefined, page }
  const query = useListSubscriptionInvoices(params)
  const summary = useGetSubscriptionBillingSummary()
  const client = useQueryClient()
  const canEdit = useCan('finance.edit')
  const refresh = () => {
    void client.invalidateQueries({ queryKey: getListSubscriptionInvoicesQueryKey() })
    void client.invalidateQueries({ queryKey: getGetSubscriptionBillingSummaryQueryKey() })
  }

  const retry = async (row: SubscriptionInvoiceRow) => {
    try {
      const result = await retrySubscriptionInvoiceBilling(row.id)
      notifySuccess(result.message)
      refresh()
    } catch {
      notifyError('Não foi possível pedir o boleto agora.', () => void retry(row))
    }
  }

  let body
  if (query.isPending) body = <Skeleton className="h-48" />
  else if (query.isError) body = <ErrorState message="Confira a conexão e tente de novo. Se continuar, o Financeiro pode estar fora do ar." onRetry={() => query.refetch()} />
  else if (query.data.items.length === 0) {
    body = (
      <EmptyState title={month || pendingOnly ? 'Nenhuma cobrança com esses filtros.' : 'Nenhuma assinatura ativa.'}
        description={month || pendingOnly ? 'Limpe os filtros para ver todas.' : 'A cobrança começa quando um orçamento com plano mensal é aprovado.'}
        action={<Link to="/app/orcamentos" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Criar pelo orçamento</Link>} />
    )
  } else {
    const rows = query.data.items
    const actions = (r: SubscriptionInvoiceRow) => {
      const can = actionsOf(r)
      if (!canEdit || !can.bill) return null
      return (
      <div className="flex flex-wrap gap-2">
        <button type="button" onClick={() => void retry(r)} className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">{can.bill}</button>
        {!can.sendWithoutSlip ? null : (
          <ConfirmDialog verb="Enviar sem boleto" done="Enviado" title="Enviar a cobrança sem o boleto?"
            description="O cliente recebe por e-mail só a mensalidade, o valor e o vencimento, sem linha digitável nem Pix. O título continua em aberto. O boleto sai depois, num segundo e-mail, quando você usar &quot;Tentar de novo&quot; e o banco emitir."
            onConfirm={async () => { await sendSubscriptionInvoiceWithoutSlip(r.id, { confirm: true }); refresh() }}
            trigger={<button type="button" className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold">Enviar sem boleto</button>} />
        )}
      </div>
      )
    }
    const title = (r: SubscriptionInvoiceRow) => (r.receivableId
      ? <Link to="/app/financeiro/receber/$id" params={{ id: r.receivableId }} className="font-semibold text-primary hover:underline">{r.receivableNumber}</Link>
      : <span className="text-muted-foreground">Sem título</span>)
    body = (
      <>
        <div className="hidden overflow-x-auto rounded-md border border-border bg-card md:block">
          <table className="w-full text-sm" aria-label="Cobranças de assinaturas">
            <thead className="border-b border-border text-xs text-muted-foreground">
              <tr>
                <th className="px-3 py-2 text-left">Competência <Dica nome="Competência" texto={DICAS.competencia} /></th>
                <th className="px-3 py-2 text-left">Cliente</th>
                <th className="px-3 py-2 text-left">Título</th>
                <th className="px-3 py-2 text-right">Valor</th>
                <th className="px-3 py-2 text-left">Vencimento</th>
                <th className="px-3 py-2 text-left">Situação</th>
                <th className="px-3 py-2 text-left"><span className="sr-only">Ações</span></th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id} className="border-b border-border align-top last:border-0">
                  <td className="px-3 py-2 tabular-nums">{competenceLabel(r.competence)}{r.kind === 'Prorated' ? <span className="ml-1 text-xs text-muted-foreground">proporcional <Dica nome="Proporcional" texto={DICAS.proporcional} /></span> : null}</td>
                  <td className="px-3 py-2">{r.partyName}</td>
                  <td className="px-3 py-2">{title(r)}</td>
                  <td className="px-3 py-2 text-right"><Money value={r.amount} /></td>
                  <td className="px-3 py-2 tabular-nums">{formatDate(r.dueDate)}</td>
                  <td className="px-3 py-2">
                    <StatusChip tone={chipOf(r.chip).tone}>{chipOf(r.chip).label}</StatusChip>
                    {r.chip === 'Courtesy' ? <Dica nome="Cortesia" texto={DICAS.cortesia} /> : null}
                    {r.status === 'BillingPending' && r.billingError ? <p className="mt-1 max-w-xs text-xs text-muted-foreground">{r.billingError}</p> : null}
                  </td>
                  <td className="px-3 py-2">{actions(r)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <ul className="space-y-2 md:hidden" aria-label="Cobranças de assinaturas">
          {rows.map((r) => (
            <li key={r.id} className="rounded-md border border-border bg-card p-3 text-sm">
              <div className="flex items-start justify-between gap-2">
                <div>
                  <p className="font-semibold">{r.partyName}</p>
                  <p className="text-xs text-muted-foreground tabular-nums">Competência {competenceLabel(r.competence)} · vence {formatDate(r.dueDate)}</p>
                </div>
                <StatusChip tone={chipOf(r.chip).tone}>{chipOf(r.chip).label}</StatusChip>
              </div>
              <div className="mt-2 flex items-center justify-between gap-2"><span>{title(r)}</span><Money value={r.amount} /></div>
              {r.status === 'BillingPending' && r.billingError ? <p className="mt-1 text-xs text-muted-foreground">{r.billingError}</p> : null}
              <div className="mt-2">{actions(r)}</div>
            </li>
          ))}
        </ul>
        {query.data.total > query.data.pageSize ? (
          <div className="mt-3 flex items-center justify-end gap-2 text-sm">
            <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)} className="rounded-md border border-border px-3 py-1.5 disabled:opacity-50">Anterior</button>
            <span className="tabular-nums">Página {page}</span>
            <button type="button" disabled={page * query.data.pageSize >= query.data.total} onClick={() => setPage(page + 1)} className="rounded-md border border-border px-3 py-1.5 disabled:opacity-50">Próxima</button>
          </div>
        ) : null}
      </>
    )
  }

  const exhausted = (summary.data?.exhausted ?? 0) + (summary.data?.awaitingManual ?? 0)
  return (
    <>
      <PageHeading title="Financeiro: Cobranças de assinaturas" description="A mensalidade de cada mês: título em A receber, boleto com Pix e envio ao cliente." />
      {exhausted > 0 ? (
        <section role="status" className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">
          <span>{exhausted === 1 ? '1 assinatura sem boleto' : `${exhausted} assinaturas sem boleto`}: o título está salvo; veja o motivo em cada linha.</span>
          {pendingOnly ? null : <button type="button" onClick={() => { setPendingOnly(true); setPage(1) }} className="rounded-md border border-border bg-card px-2.5 py-1 font-semibold text-foreground">Ver as sem boleto</button>}
        </section>
      ) : null}
      <div className="mb-3 flex flex-wrap items-end gap-3 text-sm">
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">Mês da competência</span>
          <input type="month" value={month} onChange={(e) => { setMonth(e.target.value); setPage(1) }} className="rounded-md border border-input bg-background px-2 py-1.5" />
        </label>
        <label className="flex items-center gap-2 py-1.5">
          <input type="checkbox" checked={pendingOnly} onChange={(e) => { setPendingOnly(e.target.checked); setPage(1) }} />
          Só as sem boleto
        </label>
      </div>
      {body}
      <SettingsCard canEdit={canEdit} />
    </>
  )
}

/** Parâmetros (CA 1, 7 e 12): antecedência e auto-cobrança com finance.edit; a conta de receita aparece e troca em Configurações com finance.approve. */
function SettingsCard({ canEdit }: { canEdit: boolean }) {
  const settings = useGetSubscriptionBillingSettings()
  const client = useQueryClient()
  const [lead, setLead] = useState<string | null>(null)
  const [auto, setAuto] = useState<boolean | null>(null)
  const [error, setError] = useState<string | null>(null)
  if (settings.isPending) return <Skeleton className="mt-4 h-24" />
  if (settings.isError) return <ErrorState className="mt-4" title="Não foi possível carregar os parâmetros." onRetry={() => settings.refetch()} />
  const current = settings.data
  const leadValue = lead ?? String(current.leadDays)
  const autoValue = auto ?? current.autoBilling
  const save = async () => {
    setError(null)
    try {
      await updateSubscriptionBillingSettings({ leadDays: Number(leadValue), autoBilling: autoValue, revenueAccountId: current.revenueAccountId ?? null })
      await client.invalidateQueries({ queryKey: getGetSubscriptionBillingSettingsQueryKey() })
      setLead(null)
      setAuto(null)
      notifySuccess('Parâmetros salvos')
    } catch {
      setError('Não foi possível salvar. A antecedência vai de 1 a 45 dias.')
    }
  }

  return (
    <section aria-label="Parâmetros da cobrança" className="mt-6 rounded-md border border-border bg-card p-4 text-sm">
      <h2 className="mb-3 text-base font-semibold">Parâmetros</h2>
      <div className="flex flex-wrap items-end gap-4">
        <label className="flex flex-col gap-1">
          <span className="text-xs text-muted-foreground">Antecedência (dias antes do vencimento)</span>
          <input type="number" min={1} max={45} value={leadValue} disabled={!canEdit} onChange={(e) => setLead(e.target.value)} className="w-28 rounded-md border border-input bg-background px-2 py-1.5 tabular-nums" />
        </label>
        <label className="flex items-center gap-2 py-1.5">
          <input type="checkbox" checked={autoValue} disabled={!canEdit} onChange={(e) => setAuto(e.target.checked)} />
          Emitir o boleto e enviar ao cliente automaticamente
        </label>
        <p className="py-1.5 text-muted-foreground">Conta de receita: <span className="font-semibold text-foreground">{current.revenueAccountName ?? 'Receita de assinaturas (criada na 1ª cobrança)'}</span></p>
        {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 font-semibold text-primary-foreground">Salvar parâmetros</button> : null}
      </div>
      {error ? <p role="alert" className="mt-2 text-crit-ink">{error}</p> : null}
    </section>
  )
}
