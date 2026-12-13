import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useId, useState } from 'react'
import {
  confirmChannelPayout, confirmChannelPayouts, getGetChannelPayoutQueryKey, getListChannelPayoutsQueryKey, getListChannelPayoutWeeksQueryKey, previewChannelPayoutConfirmation,
  previewChannelPayoutConfirmations, undoChannelPayoutConfirmation,
} from '@/api/generated/bemaqui'
import type { PayoutConfirmationPreview, PayoutConfirmManyResult, PayoutDecisionsRequest, PayoutDetailDto, PayoutListRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime, formatMoney } from '@/lib/format'
import {
  CONFIRM, CONFIRM_DICAS, CONFIRM_ERROR, CONFIRMED, DESKTOP_ONLY, DIFFERENCE_DECISIONS, type DifferenceDecision, effectText, FEE_SEAL, LINE_CHOICE, manyResultText, NEXT_STEP_CONFIRM,
  NO_ORDER_DECISIONS, type NoOrderDecision, RETRY, SEE_RESULT, SELF_CONFIRMED, signedMoney, statementLineText, UNDO, UNDONE,
} from './payouts'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const field = 'min-h-11 w-full rounded-md border border-input bg-background px-3 py-2 text-sm'

type Decisions = { orders: Record<string, DifferenceDecision>; noOrder?: NoOrderDecision; justification: string; line?: string }

const EMPTY: Decisions = { orders: {}, justification: '' }

const toRequest = (d: Decisions): PayoutDecisionsRequest => ({
  orders: Object.entries(d.orders).map(([orderExternalId, decision]) => ({ orderExternalId, decision })),
  noOrder: d.noOrder ?? null,
  justification: d.justification.trim() || null,
  statementLineId: d.line ?? null,
})

const errorText = (e: unknown) => (e instanceof ApiError ? e.message : CONFIRM_ERROR)

/** O efeito antes de confirmar (CA 7), o selo da contadora (CA 20) e o que bloqueia. */
function Effect({ preview }: { preview: PayoutConfirmationPreview }) {
  return (
    <div className="space-y-2">
      <p>{effectText(preview)}</p>
      {preview.expenseLines.length > 0 ? (
        <ul className="space-y-1">
          {preview.expenseLines.map((e) => (
            <li key={e.feeKind} className="flex flex-wrap justify-between gap-2"><span>{e.label}{e.ledgerAccountName ? ` → ${e.ledgerAccountName}` : ''}</span><span>{formatMoney(e.amount)}</span></li>
          ))}
        </ul>
      ) : null}
      {preview.feeAccountsToConfirm ? <span className="inline-flex items-center"><StatusChip tone="warn">{FEE_SEAL}</StatusChip><Dica nome={FEE_SEAL} texto={CONFIRM_DICAS.contadora} /></span> : null}
      {preview.statementLine ? <p className="text-muted-foreground">Linha do extrato: {formatMoney(preview.statementLine.amount)}</p> : null}
    </div>
  )
}

/**
 * Detalhe do repasse (MKT-00m2 CA 7, 10, 11, 18 e 20): "Confirmar repasse" com o efeito, as decisões da diferença e a justificativa; confirmado, "Desfazer a
 * confirmação" com motivo. Só para quem aprova nos canais; no celular, só leitura ("Disponível no computador").
 */
export function PayoutConfirmActions({ payout }: { payout: PayoutDetailDto }) {
  const mobile = useMediaQuery(MOBILE)
  const client = useQueryClient()
  const [justConfirmed, setJustConfirmed] = useState(false)
  if (!payout.canApprove) return null
  const confirmed = payout.situation === 'Confirmed'
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetChannelPayoutQueryKey(payout.id) })
    await client.invalidateQueries({ queryKey: getListChannelPayoutsQueryKey() })
    await client.invalidateQueries({ queryKey: getListChannelPayoutWeeksQueryKey() })
  }
  return (
    <section aria-label="Confirmação do repasse" className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
      {confirmed ? (
        <div className="flex flex-wrap items-center gap-2">
          <span>Confirmado{payout.confirmedByName ? ` por ${payout.confirmedByName}` : ''}{payout.confirmedAt ? ` em ${formatDateTime(payout.confirmedAt)}` : ''}.</span>
          {payout.selfConfirmed ? <StatusChip tone="warn">{SELF_CONFIRMED}</StatusChip> : null}
          <Link to="/app/canais/resultado" search={{ conta: payout.accountId } as never} className="font-semibold text-primary">{SEE_RESULT}</Link>
        </div>
      ) : payout.undoneAt ? (
        <p className="text-muted-foreground">Confirmação desfeita em {formatDateTime(payout.undoneAt)}{payout.undoReason ? `: ${payout.undoReason}` : ''}.</p>
      ) : null}
      {mobile ? (
        <p className="text-muted-foreground">{confirmed ? UNDO : CONFIRM}: {DESKTOP_ONLY}</p>
      ) : confirmed ? (
        <UndoDialog payout={payout} onDone={refresh} />
      ) : (
        <ConfirmOneDialog payout={payout} onDone={async () => { setJustConfirmed(true); await refresh() }} />
      )}
      {justConfirmed && confirmed ? <p role="status">{CONFIRMED}. Próximo passo: <Link to="/app/canais/resultado" search={{ conta: payout.accountId } as never} className="font-semibold text-primary">{SEE_RESULT}</Link></p> : null}
    </section>
  )
}

function ConfirmOneDialog({ payout, onDone }: { payout: PayoutDetailDto; onDone: () => Promise<void> }) {
  const [open, setOpen] = useState(false)
  const [decisions, setDecisions] = useState<Decisions>(EMPTY)
  // A prévia é relida no servidor a cada decisão (nunca calculada na tela).
  const justificationId = useId()
  const lineId = useId()
  const request = toRequest(decisions)
  const previewQuery = useQuery({
    queryKey: ['payout-confirmation-preview', payout.id, request],
    queryFn: () => previewChannelPayoutConfirmation(payout.id, request),
    enabled: open,
    placeholderData: keepPreviousData,
    gcTime: 0,
  })
  const preview = open ? previewQuery.data ?? null : null
  const loadError = previewQuery.isError ? errorText(previewQuery.error) : null

  const blocks = preview?.blocks ?? []
  const preconditions = preview ? blocks.map((b) => ({ ok: false, text: b.message })) : [{ ok: false, text: loadError ?? 'Calculando o efeito da confirmação…' }]
  return (
    <ConfirmDialog verb={CONFIRM} done={CONFIRMED} title={`${CONFIRM} ${payout.number}`} size="lg" open={open} onOpenChange={setOpen}
      onOpen={() => setDecisions(EMPTY)}
      trigger={<button type="button" className={primary}>{CONFIRM}</button>}
      description={<span className="inline-flex items-center">Baixa os títulos contra o canal pela linha do extrato e lança as tarifas como despesa.<Dica nome={CONFIRM} texto={CONFIRM_DICAS.confirmar} /></span>}
      preconditions={preconditions}
      impact={preview ? <Effect preview={preview} /> : loadError ? <p role="alert">{loadError} <button type="button" className="font-semibold text-primary" onClick={() => void previewQuery.refetch()}>{RETRY}</button></p> : null}
      onConfirm={async () => {
        await confirmChannelPayout(payout.id, { version: preview?.version ?? payout.version, decisions: toRequest(decisions) })
        await onDone()
      }}>
      {preview && preview.statementLines.length > 1 ? (
        <div className="flex flex-col gap-1 text-sm">
          <span className="inline-flex items-center"><label htmlFor={lineId} className="font-semibold">{LINE_CHOICE}</label><Dica nome={LINE_CHOICE} texto={CONFIRM_DICAS.linha} /></span>
          <select id={lineId} className={field} value={decisions.line ?? ''} onChange={(e) => setDecisions((s) => ({ ...s, line: e.target.value || undefined }))}>
            <option value="">Escolha a linha do saque</option>
            {preview.statementLines.map((l) => <option key={l.id} value={l.id}>{statementLineText(l)}</option>)}
          </select>
        </div>
      ) : null}
      {preview && preview.differences.length > 0 ? (
        <fieldset className="space-y-2">
          <legend className="font-semibold">Diferenças por pedido</legend>
          {preview.differences.map((d) => (
            <label key={d.orderExternalId} className="flex flex-wrap items-center justify-between gap-2 text-sm">
              <span className="tabular-nums">Pedido {d.orderExternalId}: {signedMoney(d.difference)}</span>
              <select className={`${field} w-auto`} value={decisions.orders[d.orderExternalId] ?? ''}
                onChange={(e) => setDecisions((s) => ({ ...s, orders: { ...s.orders, [d.orderExternalId]: e.target.value as DifferenceDecision } }))}>
                <option value="">Decidir a diferença</option>
                {DIFFERENCE_DECISIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
              </select>
            </label>
          ))}
        </fieldset>
      ) : null}
      {preview && preview.noOrderCount > 0 ? (
        <label className="flex flex-col gap-1 text-sm font-semibold">
          Movimentações sem pedido ({preview.noOrderCount}, {formatMoney(preview.noOrderTotal)})
          <select className={field} value={decisions.noOrder ?? ''} onChange={(e) => setDecisions((s) => ({ ...s, noOrder: (e.target.value || undefined) as NoOrderDecision | undefined }))}>
            <option value="">Escolha o que fazer</option>
            {NO_ORDER_DECISIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
          </select>
        </label>
      ) : null}
      {preview && preview.differences.length > 0 ? (
        <div className="space-y-1 text-sm">
          <label htmlFor={justificationId} className="font-semibold">Justificativa da diferença</label>
          <textarea id={justificationId} maxLength={500} rows={2} className={field} value={decisions.justification}
            onChange={(e) => setDecisions((s) => ({ ...s, justification: e.target.value }))} />
        </div>
      ) : null}
    </ConfirmDialog>
  )
}

function UndoDialog({ payout, onDone }: { payout: PayoutDetailDto; onDone: () => Promise<void> }) {
  const [reason, setReason] = useState('')
  const reasonId = useId()
  return (
    <ConfirmDialog verb={UNDO} done={UNDONE} title={`${UNDO} do repasse ${payout.number}`} destructive onOpen={() => setReason('')}
      trigger={<button type="button" className={secondary}>{UNDO}</button>}
      description="As baixas e as despesas do canal são estornadas (nada é apagado), a linha do extrato volta para conciliar e o repasse volta a conferido."
      preconditions={[{ ok: reason.trim().length > 0, text: 'Informe o motivo.' }]}
      onConfirm={async () => {
        await undoChannelPayoutConfirmation(payout.id, { version: payout.version, reason: reason.trim() })
        await onDone()
      }}>
      <div className="space-y-1 text-sm">
        <label htmlFor={reasonId} className="font-semibold">Motivo</label>
        <textarea id={reasonId} maxLength={200} rows={2} className={field} value={reason} onChange={(e) => setReason(e.target.value)} />
      </div>
    </ConfirmDialog>
  )
}

/**
 * "Confirmar N repasses sem diferença" (CA 8, 9 e 20): o número vem da seleção (nada vem marcado ao abrir); a confirmação soma os efeitos; um 2FA para o conjunto
 * (o servidor pede); o resultado sai em aria-live, com os que ficaram de fora, o motivo e a ação.
 */
export function ConfirmManyBar({ selected, onDone }: { selected: PayoutListRow[]; onDone: () => void }) {
  const client = useQueryClient()
  const [open, setOpen] = useState(false)
  const [result, setResult] = useState<PayoutConfirmManyResult | null>(null)
  const ids = selected.map((p) => p.id)
  const previewsQuery = useQuery({
    queryKey: ['payout-confirmation-previews', ids],
    queryFn: () => previewChannelPayoutConfirmations({ ids }),
    enabled: open && ids.length > 0,
    gcTime: 0,
  })
  const previews = open ? previewsQuery.data ?? null : null
  const loadError = previewsQuery.isError ? errorText(previewsQuery.error) : null

  const ready = (previews ?? []).filter((p) => p.noDifference)
  const out = (previews ?? []).filter((p) => !p.noDifference)
  const sum = (key: 'titles' | 'cash' | 'expenses' | 'acceptedDifference') => ready.reduce((s, p) => s + p[key], 0)
  const failed = result?.items.filter((i) => !i.confirmed) ?? []
  return (
    <>
      {selected.length > 0 ? (
        <div className="sticky bottom-0 z-10 flex flex-wrap items-center gap-3 rounded-md border border-border bg-card p-3 shadow-sm">
          <span className="text-sm tabular-nums">{selected.length} {selected.length === 1 ? 'selecionado' : 'selecionados'}</span>
          <ConfirmDialog verb={NEXT_STEP_CONFIRM(ready.length || selected.length)} done="" title={NEXT_STEP_CONFIRM(selected.length)} size="lg" open={open} onOpenChange={setOpen}
            trigger={<button type="button" className={primary}>{NEXT_STEP_CONFIRM(selected.length)}</button>}
            description={<span className="inline-flex items-center">Cada repasse é confirmado separado; o que tiver problema fica de fora, com o motivo.<Dica nome="Sem diferença" texto={CONFIRM_DICAS.semDiferenca} /></span>}
            preconditions={previews ? [{ ok: ready.length > 0, text: 'Nenhum repasse da seleção está sem diferença.' }] : [{ ok: false, text: loadError ?? 'Calculando o efeito da confirmação…' }]}
            impact={previews ? <p>{effectText({ titles: sum('titles'), cash: sum('cash'), expenses: sum('expenses'), acceptedDifference: sum('acceptedDifference') })}</p> : null}
            impactList={previews ? {
              label: 'Vão ser confirmados',
              items: ready.map((p) => ({ key: p.id, primary: p.number, secondary: formatMoney(p.cash) })),
              refused: out.map((p) => ({ key: p.id, primary: p.number, reason: p.blocks[0]?.message ?? 'Este repasse tem diferença: confirme um a um.' })),
            } : undefined}
            onConfirm={async () => {
              const items = ready.map((p) => ({ id: p.id, version: p.version }))
              const done = await confirmChannelPayouts({ items })
              setResult(done)
              await client.invalidateQueries({ queryKey: getListChannelPayoutsQueryKey() })
              await client.invalidateQueries({ queryKey: getListChannelPayoutWeeksQueryKey() })
              onDone()
            }} />
          <button type="button" className={secondary} onClick={onDone}>Limpar a seleção</button>
        </div>
      ) : null}
      <div aria-live="polite" className="text-sm empty:hidden">
        {result ? (
          <div className="space-y-1 rounded-md border border-border bg-card p-3">
            <p className="font-semibold">{manyResultText(result.confirmed, result.failed)}</p>
            {failed.length > 0 ? (
              <ul className="space-y-1">
                {failed.map((f) => (
                  <li key={f.id}>
                    <Link to="/app/canais/repasses/$id" params={{ id: f.id }} className="font-semibold text-primary">{f.number ?? f.id}</Link>: {f.message}{f.action ? ` (${f.action})` : ''}
                  </li>
                ))}
              </ul>
            ) : <Link to="/app/canais/resultado" className="font-semibold text-primary">{SEE_RESULT}</Link>}
          </div>
        ) : null}
      </div>
    </>
  )
}
