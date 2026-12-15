import { createContext, useContext } from 'react'
import type { NavArea, NavModule } from './modules'
import type { Vocabulary } from './vocabulary'

export interface NavigationValue {
  areas: NavArea[]
  all: NavModule[]
  tenantName: string
  tenantLogo?: string | null
  status: 'loading' | 'error' | 'ready'
  /** Membro do grupo Proprietário (abas só dele, ex.: Privacidade, LGPD-01a CA 2). */
  isOwner: boolean
  retry: () => void
  /** Termos do tenant (PERF-03): só o que difere do padrão. Use useTerm (navigation/vocabulary) ou <Term> (navigation/Term). */
  vocabulary: Vocabulary
  /** Área do dock (texto do ModuleAreas) → rótulo do tenant. */
  areaLabels: Readonly<Record<string, string>>
  /** Perfis de negócio ativos do tenant (ADR 0046), para os recursos por perfil (adendo da PAG-01). */
  profiles?: readonly string[]
  /** Empresa de teste (INT-12a CA 18): faixa, título "[TESTE]" e cartões "Banco simulado" e "Emissor simulado" (INT-12b). Use useSandbox (lib/sandbox). */
  sandbox?: boolean
}

export const NavigationContext = createContext<NavigationValue | null>(null)

/** O tenant tem algum dos perfis (recurso por perfil dentro de um módulo comum, adendo da ADR 0046). */
export function useHasProfile(profiles: readonly string[]): boolean {
  const { profiles: mine = [] } = useNavigation()
  return profiles.some((p) => mine.includes(p))
}

export function useNavigation(): NavigationValue {
  const value = useContext(NavigationContext)
  if (!value) throw new Error('useNavigation fora do NavigationProvider')
  return value
}
