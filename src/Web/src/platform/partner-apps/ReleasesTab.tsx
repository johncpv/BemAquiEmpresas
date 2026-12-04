import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetPlatformPartnerAppQueryKey, getListPartnerAppReleasesQueryKey, releasePartnerApp, retryPartnerAppWithdrawal, useGetTenantModules, useListPartnerAppReleases,
  useListTenants, withdrawPartnerAppRelease } from '@/api/generated/bemaqui'
import type { PartnerAppDetail, PartnerAppReleaseRow, TenantRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { inputClass } from '@/components/form/form-utils'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { PARTNER_APPS_CODE } from '@/pages/settings/integrations/partner-app'
import { SandboxChip } from '../SandboxChip'
import { ActionDialog } from './ActionDialog'
import { canReleaseTo } from './partner-app-rules'

const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'rounded-md border border-border px-3 py-1.5 text-sm font-semibold'
export const ONLY_HOMOLOGATED = 'Só um aplicativo homologado pode ser liberado para uma empresa.'
/** Em teste e Em homologação (INT-12a CA 25): só empresa de teste. */
export const ONLY_SANDBOX = 'Em teste e em homologação, o aplicativo só pode ser liberado para uma empresa de teste.'
const USAGE_TIP = 'Atualizado no máximo uma vez por minuto por empresa. Serve para saber se o aplicativo está em uso, não para auditoria.'
const CONNECTION: Record<string, string> = { Connected: 'Conectado', NotConnected: 'Não conectado', NeedsReauthorization: 'Precisa autorizar de novo' }

/** Alerta do CA 17: a empresa escolhida sem o módulo Aplicativos parceiros. */
function ModuleWarning({ tenant }: { tenant: TenantRow }) {
  const modules = useGetTenantModules(tenant.id)
  const off = modules.data && !modules.data.some((m) => m.code === PARTNER_APPS_CODE && m.released)
  if (!off) return null
  return (
    <p role="alert" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
      Esta empresa não tem o módulo Aplicativos parceiros. O aplicativo só aparece para ela depois de liberar o módulo.{' '}
      <Link to="/plataforma/tenants/$key" params={{ key: tenant.key }} search={{ aba: 'modulos' } as never} className="font-semibold underline">Abrir módulos da empresa</Link>
    </p>
  )
}

/**
 * Busca do tenant (CA 16): `GET /platform/tenants`, só os ativos, com o chip "Teste" na empresa de teste (INT-12a CA 25). Aplicativo ainda não
 * homologado só busca empresa de teste.
 */
function TenantPicker({ selected, onSelect, sandboxOnly }: { selected: TenantRow | null; onSelect: (t: TenantRow | null) => void; sandboxOnly: boolean }) {
  const [q, setQ] = useState('')
  const tenants = useListTenants({ page: 1, pageSize: 8, q: q.trim() || undefined, kind: sandboxOnly ? 'teste' : undefined }, { query: { enabled: q.trim().length >= 2 } })
  const active = (tenants.data?.items ?? []).filter((t) => t.status === 'Active')
  if (selected) {
    return (
      <div className="space-y-2">
        <p className="flex items-center justify-between gap-2 text-sm"><span><b>{selected.tradeName || selected.legalName}</b><SandboxChip tenant={selected} /></span>
          <button type="button" onClick={() => onSelect(null)} className="text-sm font-semibold text-primary">Trocar empresa</button></p>
        <ModuleWarning tenant={selected} />
      </div>
    )
  }
  return (
    <div className="space-y-1">
      <label className="block space-y-1 text-sm">
        <span className="font-medium">Empresa</span>
        <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="Nome, CNPJ ou chave (2 letras ou mais)" className={inputClass} />
      </label>
      {q.trim().length >= 2 && tenants.data && active.length === 0 ? <p className="text-sm text-muted-foreground">{sandboxOnly ? 'Nenhuma empresa de teste ativa com essa busca.' : 'Nenhuma empresa ativa com essa busca.'}</p> : null}
      <ul className="max-h-48 overflow-y-auto">
        {active.map((t) => (
          <li key={t.id}>
            <button type="button" onClick={() => onSelect(t)} className="w-full rounded-sm px-2 py-1 text-left text-sm hover:bg-muted">
              {t.tradeName || t.legalName}<SandboxChip tenant={t} /> <span className="text-xs text-muted-foreground">{t.primaryHost ?? t.key}</span>
            </button>
          </li>
        ))}
      </ul>
    </div>
  )
}

function ReleaseDialog({ app, onDone }: { app: PartnerAppDetail; onDone: () => Promise<void> }) {
  const [tenant, setTenant] = useState<TenantRow | null>(null)
  const [open, setOpen] = useState(false)
  return (
    <ActionDialog verb="Liberar para empresa" done="Liberado" title={`Liberar o ${app.name} para uma empresa`} totp open={open}
      onOpenChange={(o) => { setOpen(o); if (!o) setTenant(null) }}
      extra={<TenantPicker selected={tenant} onSelect={setTenant} sandboxOnly={app.status !== 'Homologated'} />}
      onConfirm={async ({ totpCode }) => {
        if (!tenant) throw new ApiError(422, { detail: 'Escolha a empresa.' })
        await releasePartnerApp(app.clientId, { tenantKey: tenant.key, totpCode })
        await onDone()
      }}
      trigger={<button type="button" className={PRIMARY}>Liberar para empresa</button>} />
  )
}

function WithdrawDialog({ app, row, onDone }: { app: PartnerAppDetail; row: PartnerAppReleaseRow; onDone: () => Promise<void> }) {
  return (
    <ActionDialog verb="Retirar" done="Retirado" title={`Retirar o ${app.name} de ${row.tenantName}?`} destructive totp reason="reason"
      description="A conexão desta empresa é encerrada agora e não volta sozinha: se liberar de novo, o Proprietário terá de conectar outra vez."
      onConfirm={async ({ totpCode, reason }) => {
        const r = await withdrawPartnerAppRelease(app.clientId, row.tenantKey, { totpCode, reason })
        await onDone()
        if (!r.revoked) notifySuccess('Liberação retirada. O encerramento da conexão será concluído em instantes.')
      }}
      trigger={<button type="button" className="text-sm font-semibold text-crit-ink">Retirar liberação</button>} />
  )
}

/** Aba Empresas (CA 3, 16 a 18): empresas liberadas com módulo, conexão e último uso; retiradas em andamento com "Tentar de novo". */
export function ReleasesTab({ app }: { app: PartnerAppDetail }) {
  const client = useQueryClient()
  const view = useListPartnerAppReleases(app.clientId)
  const refresh = async () => {
    await Promise.all([
      client.invalidateQueries({ queryKey: getListPartnerAppReleasesQueryKey(app.clientId) }),
      client.invalidateQueries({ queryKey: getGetPlatformPartnerAppQueryKey(app.clientId) }),
    ])
  }
  const retry = async (tenantKey: string) => {
    try {
      await retryPartnerAppWithdrawal(app.clientId, tenantKey)
      notifySuccess('Nova tentativa enviada')
      await refresh()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível tentar de novo.')
    }
  }

  if (view.isPending) return <Skeleton className="h-48" />
  if (view.isError) return <ErrorState title="Não foi possível carregar as empresas." onRetry={() => view.refetch()} />

  const { releases, pendingWithdrawals, lastCallAt } = view.data
  const canRelease = canReleaseTo(app.status, true)
  const hint = app.status === 'Homologated' ? null : canRelease ? ONLY_SANDBOX : ONLY_HOMOLOGATED
  const action = canRelease
    ? <span className="flex flex-wrap items-center gap-2">{hint ? <span className="text-sm text-muted-foreground">{hint}</span> : null}<ReleaseDialog app={app} onDone={refresh} /></span>
    : app.status === 'Suspended' ? null : <p className="text-sm text-muted-foreground">{ONLY_HOMOLOGATED}</p>

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm">
          Última chamada: <span className="tabular-nums font-semibold">{lastCallAt ? formatDateTime(lastCallAt) : 'sem registro'}</span>{' '}
          <Dica nome="Última chamada" texto={USAGE_TIP} />
        </p>
        {releases.length > 0 ? action : null}
      </div>

      {pendingWithdrawals.length > 0 ? (
        <section aria-labelledby="retiradas" className="space-y-2 rounded-md border border-warn-soft bg-warn-soft p-3 text-sm text-warn-ink">
          <h2 id="retiradas" className="font-semibold">Retiradas em andamento</h2>
          <ul className="space-y-1">
            {pendingWithdrawals.map((w) => (
              <li key={w.tenantId} className="flex flex-wrap items-center justify-between gap-2">
                <span>{w.tenantName} · retirada em <span className="tabular-nums">{formatDateTime(w.withdrawnAt)}</span></span>
                <button type="button" onClick={() => void retry(w.tenantKey)} className={SECONDARY}>Tentar de novo</button>
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {releases.length === 0 ? (
        <EmptyState title="Nenhuma empresa liberada." description={canRelease ? hint ?? undefined : app.status === 'Suspended' ? 'Aplicativo suspenso não ganha empresa nova.' : ONLY_HOMOLOGATED}
          action={canRelease ? <ReleaseDialog app={app} onDone={refresh} /> : undefined} />
      ) : (
        <div className="overflow-x-auto rounded-md border border-border bg-card">
          <table className="w-full text-sm">
            <thead className="text-left text-xs text-muted-foreground">
              <tr><th className="p-2">Empresa</th><th className="p-2">Liberado em</th><th className="p-2">Módulo</th><th className="p-2">Conexão</th><th className="p-2">Último uso</th><th className="p-2" /></tr>
            </thead>
            <tbody>
              {releases.map((r) => (
                <tr key={r.tenantId} className="border-t border-border">
                  <td className="p-2 font-medium">{r.tenantName}</td>
                  <td className="p-2"><span className="tabular-nums">{formatDateTime(r.releasedAt)}</span>{r.releasedBy ? <span className="block text-xs text-muted-foreground">por {r.releasedBy}</span> : null}</td>
                  <td className="p-2">
                    {r.moduleReleased ? <StatusChip tone="ok">Liberado</StatusChip> : (
                      <span className="inline-flex items-center gap-1"><StatusChip tone="warn">Módulo desligado</StatusChip>
                        <Dica nome="Módulo desligado" texto="A empresa não tem o módulo Aplicativos parceiros. O aplicativo só aparece para ela depois de liberar o módulo." /></span>
                    )}
                  </td>
                  <td className="p-2">{r.unavailable ? <span className="text-muted-foreground">indisponível</span> : CONNECTION[r.connection ?? 'NotConnected'] ?? 'Não conectado'}</td>
                  <td className="p-2 tabular-nums">{r.unavailable ? <span className="text-muted-foreground">indisponível</span> : r.lastUsedAt ? formatDateTime(r.lastUsedAt) : '—'}</td>
                  <td className="p-2 text-right"><WithdrawDialog app={app} row={r} onDone={refresh} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
