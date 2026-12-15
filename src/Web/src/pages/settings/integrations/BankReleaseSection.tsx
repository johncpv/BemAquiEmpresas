import { useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, XCircle } from 'lucide-react'
import { useEffect, useState } from 'react'
import { getGetBankProductionReleaseQueryKey, requestBankProductionRelease, useGetBankProductionRelease } from '@/api/generated/bemaqui'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { isReleased, releaseState } from '@/lib/production-release'

const DICA = 'Enquanto a cobrança real não é liberada pelo BemAqui, a conexão pode ser testada, mas boleto, webhook e extrato ficam bloqueados. Quem pede é o Proprietário; quem aprova é o BemAqui.'

/**
 * Bloco "Cobrança real" da conta do Inter (LIB-01 CA 1, 2, 3, 6 e 7; ADR 0064): situação, pré-condições de agora uma a uma, e "Pedir liberação da cobrança real"
 * para o Proprietário, com a ciência e o 2FA de novo (o servidor pede; o diálogo do 2FA abre sozinho). Quem não é Proprietário vê a situação e quem pede.
 */
export function BankReleaseSection({ bankAccountId, stamp, className }: { bankAccountId: string; stamp?: string | null; className?: string }) {
  const client = useQueryClient()
  const params = { bankAccountId }
  const view = useGetBankProductionRelease(params)
  const [aware, setAware] = useState(false)
  const { refetch } = view
  // Testar conexão ou trocar credenciais muda as pré-condições (e pode derrubar o pedido): relê a situação.
  useEffect(() => { void refetch() }, [stamp, refetch])

  if (view.isPending) return <Skeleton className={`h-40 ${className ?? ''}`} />
  if (view.isError) return <div className={className}><ErrorState title="Não foi possível carregar a situação da cobrança real." onRetry={() => void view.refetch()} /></div>

  const r = view.data
  const chip = releaseState(r.state)
  const released = isReleased(r.state)
  const pending = r.state === 'Pending'
  const showChecks = !released && !pending

  return (
    <section aria-label="Cobrança real" className={`space-y-3 rounded-md border border-border bg-card p-4 ${className ?? ''}`}>
      <h2 className="flex items-center text-sm font-semibold uppercase tracking-wide text-muted-foreground">Cobrança real<Dica texto={DICA} nome="Cobrança real" /></h2>
      <p className="flex flex-wrap items-center gap-2 text-sm"><StatusChip tone={chip.tone}>{chip.label}</StatusChip>
        {r.number ? <span className="tabular-nums text-muted-foreground">Pedido nº {r.number}{r.requestedAt ? ` · ${formatDateTime(r.requestedAt)}` : ''}{r.requestedByName ? ` por ${r.requestedByName}` : ''}</span> : null}
      </p>
      {r.notice ? <p role="status" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">{r.notice}</p> : null}
      {r.reason ? <p className="text-sm"><span className="text-muted-foreground">Motivo: </span>{r.reason}</p> : null}
      {pending ? <p className="text-sm text-muted-foreground">O BemAqui confere a evidência e responde no sino e por e-mail{r.pendingSubjectName ? ` (conta ${r.pendingSubjectName})` : ''}.</p> : null}
      {released ? <p className="text-sm text-muted-foreground">Os boletos desta empresa são cobrança de verdade. Emitir, registrar o webhook e importar o extrato estão liberados.</p> : null}
      {showChecks ? (
        <ul aria-label="Pré-condições" className="space-y-1 text-sm">
          {r.checks.map((c) => (
            <li key={c.code} className="flex gap-2">
              {c.ok ? <CheckCircle2 aria-hidden className="mt-0.5 size-4 shrink-0 text-ok" /> : <XCircle aria-hidden className="mt-0.5 size-4 shrink-0 text-crit" />}
              <span><span className="sr-only">{c.ok ? 'Atendida: ' : 'Falta: '}</span>{c.label}{c.detail ? <span className="block text-muted-foreground">{c.detail}</span> : null}</span>
            </li>
          ))}
        </ul>
      ) : null}
      {showChecks && !r.isOwner ? <p className="text-sm text-muted-foreground">Quem pede a liberação é uma pessoa do grupo Proprietário.</p> : null}
      {showChecks && r.canRequest ? (
        <ConfirmDialog
          verb="Pedir liberação da cobrança real"
          done="Pedido enviado ao BemAqui"
          title="Pedir liberação da cobrança real?"
          description="O BemAqui confere a evidência desta conta (sem nenhum segredo) e responde no sino e por e-mail."
          onOpen={() => setAware(false)}
          preconditions={[{ ok: aware, text: 'Marque a ciência.' }]}
          onConfirm={async () => {
            const next = await requestBankProductionRelease({ bankAccountId, acknowledged: true })
            client.setQueryData(getGetBankProductionReleaseQueryKey(params), next)
          }}
          trigger={<button type="button" disabled={!r.ready} className="min-h-11 rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground disabled:opacity-60">Pedir liberação da cobrança real</button>}
        >
          <label className="flex items-start gap-2 text-sm">
            <input type="checkbox" checked={aware} onChange={(e) => setAware(e.target.checked)} className="mt-1 size-4" />
            <span>{r.acknowledgement}</span>
          </label>
        </ConfirmDialog>
      ) : null}
      {showChecks && r.canRequest && !r.ready ? <p className="text-sm text-muted-foreground">Resolva o que falta acima para pedir.</p> : null}
    </section>
  )
}
