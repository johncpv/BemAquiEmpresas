import { StatusChip } from '@/components/ui/status-chip'
import { demoBranchLabel, demoRoleLabel } from './demo-labels'

/**
 * Chip "Teste" da empresa de teste (INT-12a CA 7), na lista de tenants e na busca de empresa da aba Empresas do aplicativo (CA 25); e, nos ambientes de
 * demonstração (DEMO-02), o papel (Vitrine, Laboratório ou Modelo) e o ramo.
 */
export function SandboxChip({ tenant }: { tenant: { isSandbox?: boolean | null; kind?: string | null; demoRole?: string | null; demoBranch?: string | null } }) {
  if (tenant.isSandbox) return <StatusChip tone="warn" className="ml-2">Teste</StatusChip>
  const role = tenant.kind === 'Demo' ? demoRoleLabel(tenant.demoRole) : null
  if (!role) return null
  const branch = demoBranchLabel(tenant.demoBranch)
  return <StatusChip tone={tenant.demoRole === 'Model' ? 'neutral' : 'info'} className="ml-2">{branch ? `${role} · ${branch}` : role}</StatusChip>
}
