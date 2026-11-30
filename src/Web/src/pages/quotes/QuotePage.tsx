import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useParams, useSearch } from '@tanstack/react-router'
import { CalendarClock } from 'lucide-react'
import { useState } from 'react'
import { approveQuotePriceFloor, deleteQuote, getDownloadQuotePdfUrl, requestQuotePriceFloorApproval, getGetQuoteCostsQueryKey, getGetQuoteQueryKey, markQuoteSent, useGetQuote, useGetQuoteContract, useGetQuoteCosts } from '@/api/generated/bemaqui'
import type { ApprovalResult } from '@/api/generated/model'
import { RecordHistory } from '@/components/history/RecordHistory'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DocumentActions } from '@/components/ui/document-actions'
import { NextSteps } from '@/components/ui/next-steps'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { UrlTabs } from '@/components/ui/url-tabs'
import { Dica } from '@/help/Dica'
import { OriginChip } from './OriginChip'
import { useNavigation } from '@/navigation/navigation-context'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { PriceFloorBanner } from '@/components/ui/price-floor'
import { ApproveDialog } from './ApproveDialog'
import { ConditionsTab } from './ConditionsTab'
import { DocumentsTab } from './DocumentsTab'
import { CopyQuoteDialog } from './CopyQuoteDialog'
import { ItemsTab } from './ItemsTab'
import { LoseDialog } from './LoseDialog'
import { QuoteHeaderTab } from './QuoteHeaderTab'
import { QuoteTermsTab } from './QuoteTermsTab'
import { QUOTE_STATUS } from './quotes'
import { QuoteTotals } from './QuoteTotals'
import { RefreshCostsDialog } from './RefreshCostsDialog'
import { RevisionActions } from './RevisionActions'
import { RevisionsTab } from './RevisionsTab'
import { SIMULATION_DICAS } from './schedule-simulation'
import { ScheduleSimulationPanel } from './ScheduleSimulationPanel'

/** Orçamento (COM-01a): abas Dados, Itens e Histórico; rodapé fixo de totais; custo só com quotes.view_cost. */

export function QuotePage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const { novo, aprovar, acao, prazo } = useSearch({ strict: false }) as { novo?: string; aprovar?: string | number; acao?: string; prazo?: string | number }
  const navigate = useNavigate()
  const client = useQueryClient()
  const canCost = useCan('quotes.view_cost')
  const canEdit = useCan('quotes.edit')
  const canDelete = useCan('quotes.delete')
  const canApprove = useCan('quotes.approve')
  const query = useGetQuote(id)
  const costs = useGetQuoteCosts(id, { query: { enabled: canCost } })
  const [steps, setSteps] = useState(novo === '1')
  const [approved, setApproved] = useState<ApprovalResult | null>(null)
  const contract = useGetQuoteContract(id, { query: { enabled: query.data?.status === 'Approved' } })
  const { all } = useNavigation()
  const productionReleased = all.some((m) => m.code === 'production' && m.released)
  const [simulating, setSimulating] = useState(false)
  // PLN-05 CA 6: "Usar este prazo" só preenche o campo; vindo da nova revisão, o prazo chega em ?prazo=.
  const [proposed, setProposed] = useState<{ days: number; nonce: number } | null>(null)
  const fromUrl = prazo !== undefined && prazo !== '' && Number.isInteger(Number(prazo)) && Number(prazo) >= 0 ? Number(prazo) : null
  const proposal = proposed ?? (fromUrl === null ? null : { days: fromUrl, nonce: -1 - fromUrl })
  if (query.isPending) return <Skeleton className="h-96" />
  if (query.isError) return <ErrorState title="Não foi possível carregar o orçamento." onRetry={() => query.refetch()} />
  const quote = query.data
  const editable = canEdit && quote.status === 'Draft'
  const simulable = productionReleased && quote.isCurrent && (quote.status === 'Draft' || quote.status === 'Sent')
  const applyDays = (days: number) => {
    setProposed({ days, nonce: Date.now() })
    void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, aba: undefined }) } as never)
  }
  const proposalSaved = () => {
    setProposed(null)
    if (prazo !== undefined) void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, prazo: undefined }) } as never)
  }
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetQuoteQueryKey(id) })
    if (canCost) await client.invalidateQueries({ queryKey: getGetQuoteCostsQueryKey(id) })
  }

  return (
    <>
      <PageHeading title={`${quote.number}${quote.revision > 0 ? ` rev. ${quote.revision}` : ''} — ${quote.partyName}`}
        meta={<span className="inline-flex flex-wrap items-center gap-2"><StatusChip tone={QUOTE_STATUS[quote.status]?.tone ?? 'neutral'}>{QUOTE_STATUS[quote.status]?.label ?? quote.status}</StatusChip><OriginChip origin={quote.origin} /></span>}
        actions={
          <>
            {/* EXP-03 CA 7: baixa direto o PDF desta revisão, gerado na hora e sem gravar no histórico (o "Gerar PDF" da aba Documentos grava). */}
            <DocumentActions url={getDownloadQuotePdfUrl(id)} fileName={`${quote.number}-rev${quote.revision}.pdf`} />
            {simulable ? (
              <span className="inline-flex items-center">
                <button type="button" onClick={() => setSimulating(true)} className="inline-flex min-h-[44px] items-center gap-1.5 rounded-md border border-border px-3 py-2 text-sm font-semibold"><CalendarClock aria-hidden="true" className="size-4" />Simular prazo</button>
                <Dica nome="Simular prazo" texto={SIMULATION_DICAS.simular} />
              </span>
            ) : null}
            {canEdit && quote.isCurrent && (quote.status === 'Sent' || quote.status === 'Expired') ? <RevisionActions quote={quote} refresh={refresh} action={acao === 'prorrogar' || acao === 'revisar' ? acao : undefined} /> : null}
            {quote.status === 'Sent' && canApprove && quote.isCurrent
              ? <ApproveDialog quote={quote} {...(String(aprovar) === '1' ? { open: true, onOpenChange: (v: boolean) => { if (!v) void navigate({ to: '/app/orcamentos/$id', params: { id }, search: {} } as never) } } : {})} onApproved={async (r) => { setApproved(r); await navigate({ to: '/app/orcamentos/$id', params: { id }, search: {} } as never); await refresh() }} />
              : null}
            {quote.status === 'Sent' && canEdit && quote.isCurrent ? <LoseDialog quoteId={id} version={quote.version} onDone={refresh} /> : null}
            {editable ? <CopyQuoteDialog mode="items" quoteId={id} version={quote.version} onDone={refresh} /> : null}
            {editable && canCost ? <RefreshCostsDialog quoteId={id} version={quote.version} onDone={refresh} /> : null}
            {editable ? (
              <ConfirmDialog verb="Marcar como enviado" done="Marcado como enviado" title="Marcar o orçamento como enviado?" description="Depois de enviado, itens, custos e preços ficam só para consulta."
                preconditions={[{ ok: quote.items.some((i) => i.unitPrice > 0), text: 'Ao menos um item com preço.' }]}
                onConfirm={async () => { await markQuoteSent(id, { version: quote.version }); await refresh() }}
                trigger={<button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Marcar como enviado</button>} />
            ) : null}
            {canDelete && quote.status === 'Draft' && quote.revision === 0 ? (
              <ConfirmDialog destructive verb="Excluir orçamento" done="Orçamento excluído" title="Excluir este rascunho?" description="O número não volta para a sequência."
                onConfirm={async () => { await deleteQuote(id, { version: quote.version }); await navigate({ to: '/app/orcamentos' } as never) }}
                trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Excluir orçamento</button>} />
            ) : null}
          </>
        } />
      {steps ? <div className="mb-4"><NextSteps onDismiss={() => setSteps(false)} steps={[
        { label: 'Adicionar item', onSelect: () => { setSteps(false); document.querySelector<HTMLInputElement>('input[placeholder^="Ex.: Elevador"]')?.focus() } },
        ...(simulable ? [{ label: 'Simular prazo', onSelect: () => setSimulating(true) }] : []),
      ]} /></div> : null}
      {costs.data?.staleLaborCosts && quote.copiedFromNumber ? <p role="note" className="mb-4 rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">Custos copiados de {quote.copiedFromNumber}. Confira com 'Atualizar custos'.</p> : null}
      {approved ? (
        <div className="mb-4 space-y-2">
        {/* REC-01a: com assinatura, o e-mail de cobrança do cliente é o que leva os boletos; o alerta leva direto ao cadastro. */}
        {approved.billingEmailMissing && approved.partyId ? (
          <p role="alert" className="rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">
            Cadastre o e-mail de cobrança de {quote.partyName} para enviar os boletos.{' '}
            <button type="button" className="font-semibold underline" onClick={() => void navigate({ to: '/app/cadastros/terceiros/$id', params: { id: approved.partyId! } } as never)}>Abrir o cadastro</button>
          </p>
        ) : null}
        <NextSteps onDismiss={() => setApproved(null)} steps={[
          ...(approved.projectId ? [{ label: 'Ver projeto criado', onSelect: () => void navigate({ to: '/app/projetos/$id', params: { id: approved.projectId! } } as never) }] : []),
          ...(approved.subscriptions ? [{ label: 'Ver assinatura', onSelect: () => void navigate({ to: '/app/contratos/$id', params: { id: approved.contractId }, search: { aba: 'assinatura' } } as never) }] : []),
          { label: 'Ver contrato', onSelect: () => void navigate({ to: '/app/contratos/$id', params: { id: approved.contractId } } as never) },
          { label: 'Anexar contrato assinado', onSelect: () => void navigate({ to: '/app/contratos/$id', params: { id: approved.contractId }, search: { aba: 'documentos' } } as never) },
        ]} /></div>
      ) : null}
      {quote.status === 'Approved' ? (
        <p role="note" className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">
          Orçamento aprovado: só para consulta. Ajustes no contrato são feitos por aditivo.
          {contract.data?.contractId ? <> <button type="button" className="font-semibold text-primary hover:underline" onClick={() => void navigate({ to: '/app/contratos/$id', params: { id: contract.data!.contractId! } } as never)}>Ver contrato</button></> : null}
        </p>
      ) : null}
      {quote.status === 'Rejected' ? <p role="note" className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">Orçamento perdido{quote.lostDetail ? `: ${quote.lostDetail}` : ''}. Só para consulta; dá para copiar para um novo.</p> : null}
      {!quote.isCurrent ? <p role="note" className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">Há uma revisão mais recente deste orçamento. Esta fica só para consulta; veja a aba Revisões.</p> : null}
      {quote.status === 'Sent' && quote.isCurrent ? <p role="note" className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">Orçamento enviado: só para consulta. Para mudar, crie uma nova revisão.</p> : null}
      {/* PRC-04: abaixo do mínimo, enviar e aprovar pedem a aprovação de outra pessoa; o vendedor pede e segue editando. */}
      {quote.isCurrent && (quote.status === 'Draft' || quote.status === 'Sent') ? (
        <PriceFloorBanner floor={quote.priceFloor} canEdit={editable} canApprove={canApprove && quote.status === 'Draft'}
          onRequest={async () => { await requestQuotePriceFloorApproval(id, { version: quote.version }); await refresh() }}
          onApprove={async () => { await approveQuotePriceFloor(id, { version: quote.version }); await refresh() }} />
      ) : null}
      <UrlTabs label="Seções do orçamento" fallback="dados" tabs={[
        { id: 'dados', label: 'Dados', content: <QuoteHeaderTab key={quote.version} quote={quote} editable={editable} refresh={refresh} proposedDays={proposal} onSaved={proposalSaved} /> },
        { id: 'itens', label: 'Itens', content: <ItemsTab quote={quote} costs={costs.data} editable={editable} refresh={refresh} /> },
        { id: 'condicoes', label: 'Condições', content: <ConditionsTab quote={quote} editable={editable} refresh={refresh} /> },
        // COM-10a: termos do orçamento e cláusulas do contrato (editáveis no rascunho, congelados na aprovação).
        { id: 'termos', label: 'Termos', content: <QuoteTermsTab quoteId={id} onSaved={refresh} /> },
        { id: 'documentos', label: 'Documentos', content: <DocumentsTab quote={quote} refresh={refresh} /> },
        { id: 'revisoes', label: 'Revisões', content: <RevisionsTab quoteId={id} /> },
        { id: 'historico', label: 'Histórico de alterações', content: <RecordHistory entity="Quote" id={id} /> },
      ]} />
      <QuoteTotals quote={quote} costs={canCost ? costs.data : undefined} />
      {simulable ? <ScheduleSimulationPanel quote={quote} open={simulating} onOpenChange={setSimulating} onUseDays={applyDays} /> : null}
    </>
  )
}
