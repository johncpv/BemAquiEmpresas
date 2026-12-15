import { useState } from 'react'
import { reactivateTenant, reloadDemoLab, restoreDemoShowcase, resumeTenantProvisioning, suspendTenant } from '@/api/generated/bemaqui'
import type { TenantRow } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'

/** Ações do tenant (FND-03b CA 4 a 6): retomar, copiar link, suspender com motivo e reativar; na demonstração, restaurar a vitrine ou recarregar o laboratório. */
export function TenantActions({ tenant, host, failed, refresh }: { tenant: TenantRow; host?: string; failed: boolean; refresh: () => Promise<void> }) {
  const [reason, setReason] = useState('')
  const name = tenant.tradeName || tenant.legalName
  return (
    <div className="flex flex-wrap gap-2">
      <DemoTenantAction tenant={tenant} refresh={refresh} />
      {tenant.status === 'Provisioning' && failed ? (
        <button type="button" onClick={async () => { await resumeTenantProvisioning(tenant.key); notifySuccess('Provisionamento retomado'); await refresh() }} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">
          Retomar provisionamento
        </button>
      ) : null}
      {host ? (
        <button type="button" onClick={() => { void navigator.clipboard?.writeText('https://' + host); notifySuccess('Link copiado') }} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">
          Copiar link de acesso
        </button>
      ) : null}
      {tenant.status === 'Active' ? (
        <ConfirmDialog
          verb="Suspender"
          done="Tenant suspenso"
          title={`Suspender ${name}?`}
          destructive
          description={
            <span className="block space-y-2">
              <span className="block">Os usuários perdem o acesso em segundos e veem a página "Acesso suspenso".</span>
              <textarea aria-label="Motivo da suspensão" value={reason} onChange={(e) => setReason(e.target.value)} placeholder="Motivo (obrigatório)" className="w-full rounded-md border border-input bg-card p-2 text-sm text-foreground" />
            </span>
          }
          onConfirm={async () => { await suspendTenant(tenant.key, { reason }); setReason(''); await refresh() }}
          trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold text-crit-ink">Suspender</button>}
        />
      ) : null}
      {tenant.status === 'Suspended' ? (
        <ConfirmDialog
          verb="Reativar"
          done="Tenant reativado"
          title={`Reativar ${name}?`}
          description="O acesso dos usuários volta em segundos."
          onConfirm={async () => { await reactivateTenant(tenant.key); await refresh() }}
          trigger={<button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Reativar</button>}
        />
      ) : null}
    </div>
  )
}

/**
 * DEMO-03 CA 14 (pedido do PO de 15/12/2026): "Restaurar a vitrine agora" e "Recarregar do modelo" (laboratório). Só aparece na Plataforma (super admin);
 * confirma digitando a chave da empresa (o servidor confere de novo), e o motor roda em segundo plano.
 */
function DemoTenantAction({ tenant, refresh }: { tenant: TenantRow; refresh: () => Promise<void> }) {
  if (tenant.kind !== 'Demo' || (tenant.demoRole !== 'Showcase' && tenant.demoRole !== 'Lab')) return null
  const lab = tenant.demoRole === 'Lab'
  const verb = lab ? 'Recarregar do modelo' : 'Restaurar a vitrine agora'
  return (
    <ConfirmDialog
      verb={lab ? 'Recarregar' : 'Restaurar'}
      done={lab ? 'Recarregado' : 'Restaurada'}
      title={verb + '?'}
      destructive
      typed={{ word: tenant.key }}
      description={
        <span className="block">
          {lab
            ? 'O laboratório volta ao estado do modelo de hoje. O que foi feito nele fica numa cópia do banco, guardada antes da recarga.'
            : 'A vitrine volta ao estado do modelo de hoje, sem o que os visitantes fizeram. Leva poucos minutos; enquanto isso, ela mostra "em preparo".'}
        </span>
      }
      onConfirm={async () => {
        await (lab ? reloadDemoLab(tenant.key, { confirmation: tenant.key }) : restoreDemoShowcase(tenant.key, { confirmation: tenant.key }))
        await refresh()
      }}
      trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">{verb}</button>}
    />
  )
}
