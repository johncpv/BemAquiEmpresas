import { useState } from 'react'
import { reconcileSettlementGroup } from '@/api/generated/bemaqui'
import type { ReconGroup } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { groupState, RESUMIDO_DICA } from './reconciliation'
import { LineSummary, SEGREGATION, TransactionSummary } from './ReconciliationDialogs'

const primary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-50'
const secondary = 'inline-flex min-h-11 items-center justify-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-50'
const link = 'inline-flex min-h-11 items-center px-2 text-sm font-semibold text-primary hover:underline'

/**
 * INT-14b: um grupo do lote do aplicativo. O lançamento resumido em cima; as linhas do extrato do dia com a caixa de marcar (as sugeridas já marcadas), para tirar
 * as que não são da operação (CA 5); soma, quantidade e diferença sempre à vista (CA 1). Soma igual: "Conciliar o grupo" (CA 2); menor: só "Confirmar parcial" (CA 3);
 * maior: nada, com o motivo. Grupo com linha de OFX importado por mim: bloqueado com o motivo (segregação da BNK-03b).
 */
export function SettlementGroupCard({ accountId, group, canEdit, onDone }: { accountId: string; group: ReconGroup; canEdit: boolean; onDone: (label: string, batchId: string) => Promise<void> }) {
  const [chosen, setChosen] = useState<string[]>(group.selected)
  const [open, setOpen] = useState(group.candidates.length <= 10)
  const picked = group.candidates.filter((c) => chosen.includes(c.id))
  const state = groupState(group.remaining, picked.map((c) => c.amount))
  const blocked = picked.some((c) => c.blocked)
  const toggle = (id: string) => setChosen((list) => (list.includes(id) ? list.filter((x) => x !== id) : [...list, id]))
  const partial = state.action === 'partial'
  const reason = blocked
    ? group.blockedReason ?? SEGREGATION
    : state.action === 'exceeds'
      ? 'As linhas marcadas somam mais que o lançamento. Tire as que não são da operação.'
      : state.action === 'empty' ? 'Marque as linhas do extrato que são deste lançamento.' : null

  return (
    <li className={`space-y-3 rounded-md border bg-card p-3 ${state.action === 'complete' ? 'border-border' : 'border-l-4 border-warn-ink'}`}>
      <div className="grid gap-2 sm:grid-cols-[1fr_auto] sm:items-start">
        <div className="space-y-1">
          <TransactionSummary tx={group.transaction} />
          <p className="flex flex-wrap items-center gap-1 text-xs text-muted-foreground">
            <span className="inline-flex items-center">Lançamento resumido<Dica nome="Lançamento resumido" texto={RESUMIDO_DICA} /></span>
            <span>· {group.typeLabel} · {group.count} {group.count === 1 ? 'movimento' : 'movimentos'} · {group.appName} · lote {group.batchExternalId}</span>
          </p>
          {group.alreadyLinked !== 0 ? <p className="text-xs">Já ligado por grupo parcial: <Money value={group.alreadyLinked} /> · falta <Money value={group.remaining} /></p> : null}
        </div>
        <div className="space-y-1 text-sm tabular-nums sm:text-right" aria-live="polite">
          <p>Soma <b><Money value={state.sum} /></b> · {state.count} {state.count === 1 ? 'linha' : 'linhas'}</p>
          <p>
            {state.difference === 0
              ? <StatusChip tone="ok">Diferença R$ 0,00</StatusChip>
              : <StatusChip tone="warn">Diferença <Money value={state.difference} /></StatusChip>}
          </p>
        </div>
      </div>

      <div>
        <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className={link}>
          {open ? 'Esconder as linhas do extrato' : `Ver as ${group.candidates.length} linhas do extrato`}
        </button>
        {open ? (
          <ul className="max-h-96 space-y-1 overflow-y-auto" aria-label="Linhas do extrato do grupo">
            {group.candidates.map((c) => (
              <li key={c.id} className="flex items-start gap-2 rounded-md border border-border px-2 py-1">
                <input type="checkbox" className="mt-1 size-5" checked={chosen.includes(c.id)} disabled={!canEdit} onChange={() => toggle(c.id)}
                  aria-label={`${formatDate(c.date)} ${c.description}`} />
                <div className="min-w-0 flex-1"><LineSummary line={c} /></div>
              </li>
            ))}
          </ul>
        ) : null}
      </div>

      {reason ? <p className="text-xs text-warn-ink">{reason}</p> : null}
      {canEdit ? (
        <span className="flex flex-wrap items-center justify-end gap-2">
          <ConfirmDialog size="lg" verb={partial ? 'Confirmar parcial' : 'Conciliar o grupo'} done={partial ? 'Grupo conciliado em parte' : 'Grupo conciliado'}
            title={partial ? `Confirmar parcial: ${state.count} linhas?` : `Conciliar ${state.count} linhas com o lançamento resumido?`}
            description={partial
              ? 'As linhas marcadas ficam conciliadas, o lançamento continua aberto com o que falta e o lote fica "Parcialmente conciliado". Quando o resto aparecer no extrato, o grupo volta sugerindo só o que falta.'
              : 'As linhas marcadas ficam conciliadas com o lançamento resumido. Para desfazer, use "Desfazer conciliação" em Conciliadas.'}
            impactList={{
              label: 'Linhas do extrato',
              items: picked.slice(0, 50).map((c) => ({ key: c.id, primary: <>{formatDate(c.date)} · <Money value={c.amount} /></>, secondary: c.description })),
              total: <>Soma <Money value={state.sum} /> · falta <Money value={state.difference} /></>,
            }}
            onConfirm={async () => {
              const r = await reconcileSettlementGroup(accountId, {
                transactionId: group.transaction.id, transactionVersion: group.transaction.version, lines: picked.map((c) => ({ id: c.id, version: c.version })), partial,
              })
              await onDone(r.complete ? `${r.lines} linhas conciliadas com o lançamento resumido` : `${r.lines} linhas conciliadas; faltam ${Math.abs(r.remaining).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })}`, group.batchId)
            }}
            trigger={<button type="button" disabled={!!reason} title={reason ?? undefined} className={partial ? secondary : primary}>{partial ? 'Confirmar parcial' : 'Conciliar o grupo'}</button>} />
        </span>
      ) : null}
    </li>
  )
}
