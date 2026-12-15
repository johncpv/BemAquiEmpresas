import { useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, Download, XCircle } from 'lucide-react'
import {
  approveProductionRelease, getDownloadProductionReleaseDocumentUrl, getGetTenantProductionReleasesQueryKey, getListProductionReleaseRequestsQueryKey, refuseProductionRelease, suspendProductionRelease,
  useGetTenantProductionReleases,
} from '@/api/generated/bemaqui'
import type { PlatformReleaseRequestRow } from '@/api/generated/model'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { isReleased, KIND_LABEL, releaseState, requestStatus } from '@/lib/production-release'
import { ActionDialog } from './partner-apps/ActionDialog'

const PRIMARY = 'min-h-11 rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'min-h-11 rounded-md border border-border px-3 text-sm font-semibold'

/** Evidência do momento do pedido (sem segredo): pré-condições e fatos para conferir; no fiscal, o PDF para a contadora gravado no pedido (LIB-02 CA 3). */
export function ReleaseEvidence({ row }: { row: PlatformReleaseRequestRow }) {
  return (
    <div className="grid gap-3 text-sm md:grid-cols-2">
      {row.hasDocument ? (
        <a href={getDownloadProductionReleaseDocumentUrl(row.id)} download className="flex min-h-11 items-center gap-1 font-semibold text-primary underline md:col-span-2">
          <Download aria-hidden className="size-4" />Baixar o PDF para a contadora (do momento do pedido)
        </a>
      ) : null}
      <ul aria-label="Pré-condições no pedido" className="space-y-1">
        {row.checks.map((c) => (
          <li key={c.code} className="flex gap-2">
            {c.ok ? <CheckCircle2 aria-hidden className="mt-0.5 size-4 shrink-0 text-ok" /> : <XCircle aria-hidden className="mt-0.5 size-4 shrink-0 text-crit" />}
            <span><span className="sr-only">{c.ok ? 'Atendida: ' : 'Falta: '}</span>{c.label}{c.detail ? <span className="block text-muted-foreground">{c.detail}</span> : null}</span>
          </li>
        ))}
      </ul>
      <dl className="space-y-1">
        {row.facts.map((f) => (
          <div key={f.label}><dt className="text-xs text-muted-foreground">{f.label}</dt><dd className="break-all">{f.value}</dd></div>
        ))}
      </dl>
    </div>
  )
}

/** "Aprovar" e "Recusar" de um pedido pendente (LIB-01 CA 4 e 5): 2FA no ato; recusar pede o motivo. */
export function PendingActions({ row, onDone }: { row: PlatformReleaseRequestRow; onDone: () => Promise<unknown> }) {
  const label = KIND_LABEL[row.kind] ?? row.kind
  return (
    <div className="flex flex-wrap gap-2">
      <ActionDialog verb="Aprovar" done="Aprovada" totp title={`Aprovar a ${label.toLowerCase()} de ${row.tenantName}?`}
        description="O BemAqui relê a evidência agora. Se a credencial ou o certificado mudou depois do pedido, o pedido cai e a empresa pede de novo."
        trigger={<button type="button" className={PRIMARY}>Aprovar</button>}
        onConfirm={async ({ totpCode }) => { await approveProductionRelease(row.id, { totpCode }); await onDone() }} />
      <ActionDialog verb="Recusar" done="Recusada" totp reason="reason" destructive title={`Recusar a ${label.toLowerCase()} de ${row.tenantName}?`}
        description="O motivo aparece para a empresa, no sino e no e-mail. Diga o que corrigir."
        trigger={<button type="button" className={SECONDARY}>Recusar</button>}
        onConfirm={async ({ totpCode, reason }) => { await refuseProductionRelease(row.id, { reason, totpCode }); await onDone() }} />
    </div>
  )
}

/**
 * Aba "Liberações" do tenant (LIB-01 CA 4, 5 e 8; ADR 0064): cobrança real e emissão fiscal com a situação, o pedido pendente com a evidência, "Aprovar",
 * "Recusar" e "Suspender" (todos com o 2FA), e o histórico. Liberação feita por SQL aparece como "Liberada (sem pedido registrado)" e pode ser suspensa.
 */
export function TenantReleasesTab({ tenantKey }: { tenantKey: string }) {
  const client = useQueryClient()
  const view = useGetTenantProductionReleases(tenantKey)
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetTenantProductionReleasesQueryKey(tenantKey) })
    await client.invalidateQueries({ queryKey: getListProductionReleaseRequestsQueryKey() })
  }

  if (view.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-32" /><Skeleton className="h-32" /></div>
  if (view.isError) return <ErrorState title="Não foi possível carregar as liberações." onRetry={() => void view.refetch()} />

  const v = view.data
  return (
    <div className="space-y-4">
      {v.isSandbox ? <p role="note" className="rounded-md bg-info-soft p-3 text-sm text-info-ink">Empresa de teste não recebe liberação: o banco e a nota são simulados.</p> : null}
      {v.kinds.map((k) => {
        const chip = releaseState(k.state)
        const label = KIND_LABEL[k.kind] ?? k.label
        return (
          <section key={k.kind} aria-labelledby={`rel-${k.kind}`} className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h2 id={`rel-${k.kind}`} className="text-[17px] font-semibold">{label}</h2>
              <StatusChip tone={chip.tone}>{chip.label}</StatusChip>
            </div>
            {k.reason ? <p><span className="text-muted-foreground">Motivo: </span>{k.reason}</p> : null}
            {k.pending ? (
              <div className="space-y-3 rounded-md border border-border p-3">
                <p className="tabular-nums">Pedido nº {k.pending.number} · {formatDateTime(k.pending.requestedAt)}{k.pending.requestedByName ? ` por ${k.pending.requestedByName}` : ''}{k.pending.subjectName ? ` · ${k.pending.subjectName}` : ''}</p>
                <ReleaseEvidence row={k.pending} />
                <PendingActions row={k.pending} onDone={refresh} />
              </div>
            ) : k.state === 'NotReleased' ? <p className="text-muted-foreground">Nenhum pedido. Quem pede é o Proprietário da empresa, na tela da integração.</p> : null}
            {isReleased(k.state) ? (
              <ActionDialog verb="Suspender" done="Suspensa" totp reason="reason" destructive title={`Suspender a ${label.toLowerCase()} de ${v.tenantKey}?`}
                description={k.kind === 'bank' ? 'Emitir boleto, registrar webhook e importar extrato voltam a responder bloqueado na hora. Os boletos já emitidos continuam no banco.' : 'A emissão volta ao ambiente anterior na hora. As notas já emitidas continuam válidas.'}
                trigger={<button type="button" className={SECONDARY}>Suspender</button>}
                onConfirm={async ({ totpCode, reason }) => {
                  const next = await suspendProductionRelease(v.tenantKey, k.kind, { reason, totpCode })
                  client.setQueryData(getGetTenantProductionReleasesQueryKey(tenantKey), next)
                  await client.invalidateQueries({ queryKey: getListProductionReleaseRequestsQueryKey() })
                }} />
            ) : null}
          </section>
        )
      })}
      <section aria-labelledby="rel-historico" className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
        <h2 id="rel-historico" className="text-[17px] font-semibold">Histórico</h2>
        {v.history.length === 0 ? <p className="text-muted-foreground">Nenhum pedido registrado.</p> : (
          <ul className="divide-y divide-border">
            {v.history.map((h) => {
              const s = requestStatus(h.status, h.manual)
              return (
                <li key={h.id} className="space-y-1 py-2">
                  <p className="flex flex-wrap items-center gap-2"><span className="tabular-nums">nº {h.number}</span><span>{KIND_LABEL[h.kind] ?? h.kind}</span><StatusChip tone={s.tone}>{s.label}</StatusChip>
                    <span className="tabular-nums text-muted-foreground">{formatDateTime(h.requestedAt)}{h.requestedByName ? ` por ${h.requestedByName}` : ''}</span></p>
                  {h.decidedAt ? <p className="text-muted-foreground"><span className="tabular-nums">{formatDateTime(h.decidedAt)}</span>{h.decidedByEmail ? ` · ${h.decidedByEmail}` : ''}{h.decisionReason ? ` · ${h.decisionReason}` : ''}</p> : null}
                  {h.suspendedAt ? <p className="text-muted-foreground">Suspensa em <span className="tabular-nums">{formatDateTime(h.suspendedAt)}</span>{h.suspendedByEmail ? ` · ${h.suspendedByEmail}` : ''}{h.suspensionReason ? ` · ${h.suspensionReason}` : ''}</p> : null}
                </li>
              )
            })}
          </ul>
        )}
      </section>
    </div>
  )
}
