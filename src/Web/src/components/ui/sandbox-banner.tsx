import { FlaskConical } from 'lucide-react'
import { useGetTenantPublicContext } from '@/api/generated/bemaqui'
import { SANDBOX_BANNER_TEXT, useSandbox, useSandboxTitle } from '@/lib/sandbox'

/**
 * Faixa da empresa de teste (INT-12a CA 18): no topo de toda tela, sem botão de fechar, em tom de alerta (cor de estado, não o
 * acento). Liga também o prefixo "[TESTE] " no título da aba. Em empresa real não aparece e o título não muda.
 */
export function SandboxBanner({ active }: { active: boolean }) {
  useSandboxTitle(active)
  if (!active) return null
  return (
    <p role="status" data-sandbox-banner="" className="flex items-center justify-center gap-2 border-b border-warn bg-warn-soft px-4 py-1.5 text-center text-sm font-semibold text-warn-ink">
      <FlaskConical aria-hidden="true" className="size-4 shrink-0" />
      <span>{SANDBOX_BANNER_TEXT}</span>
    </p>
  )
}

/** Faixa do app principal: lê a marca do NavigationProvider (contexto público ou /me/permissions). */
export function TenantSandboxBanner() {
  return <SandboxBanner active={useSandbox()} />
}

/** Faixa das entradas sem NavigationProvider (app do caixa): só o contexto público do tenant. */
export function PublicSandboxBanner() {
  const tenant = useGetTenantPublicContext({ query: { retry: false, staleTime: Infinity } })
  return <SandboxBanner active={tenant.data?.sandbox === true} />
}
