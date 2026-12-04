import { StatusChip } from '@/components/ui/status-chip'

/** Chip "Teste" da empresa de teste (INT-12a CA 7), na lista de tenants e na busca de empresa da aba Empresas do aplicativo (CA 25). */
export function SandboxChip({ tenant }: { tenant: { isSandbox?: boolean | null } }) {
  return tenant.isSandbox ? <StatusChip tone="warn" className="ml-2">Teste</StatusChip> : null
}
