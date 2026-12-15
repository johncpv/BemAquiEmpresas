import { useEffect } from 'react'
import { Presentation } from 'lucide-react'
import { useGetTenantPublicContext } from '@/api/generated/bemaqui'
import { DEMO_BANNER_TITLE, DEMO_TITLE_PREFIX, demoRoleText } from '@/lib/demo'

/**
 * Faixa do ambiente de demonstração (DEMO-02 CA 12): no topo de toda tela, inclusive no login, no PDV, no app do operador e no Painel da TV, sem botão de
 * fechar, em âmbar de estado (token, não o acento), com o papel (vitrine ou laboratório). Liga o prefixo "[DEMO] " no título da aba. Fora da demonstração
 * não aparece. Quem decide é o catálogo, pelo contexto público do tenant.
 */
export function DemoBanner({ role }: { role: string | null | undefined }) {
  const active = role === 'showcase' || role === 'lab'
  useDemoTitle(active)
  if (!active) return null
  return (
    <p role="status" data-demo-banner="" className="flex flex-wrap items-center justify-center gap-x-2 gap-y-0.5 border-b border-warn bg-warn-soft px-4 py-1.5 text-center text-sm text-warn-ink">
      <Presentation aria-hidden="true" className="size-4 shrink-0" />
      <span className="font-semibold">{DEMO_BANNER_TITLE}</span>
      <span aria-hidden="true">·</span>
      <span>{demoRoleText(role)}</span>
    </p>
  )
}

/** Faixa pelo contexto público do tenant (serve ao app principal e às entradas sem NavigationProvider, como o caixa). */
export function PublicDemoBanner({ enabled = true }: { enabled?: boolean }) {
  const tenant = useGetTenantPublicContext({ query: { retry: false, staleTime: Infinity, enabled } })
  return <DemoBanner role={enabled ? tenant.data?.demo : null} />
}

function useDemoTitle(active: boolean) {
  useEffect(() => {
    if (!active || typeof document === 'undefined') return
    const apply = () => {
      if (!document.title.startsWith(DEMO_TITLE_PREFIX)) document.title = DEMO_TITLE_PREFIX + document.title
    }
    apply()
    const observer = new MutationObserver(apply)
    observer.observe(document.head, { subtree: true, childList: true, characterData: true })
    return () => {
      observer.disconnect()
      if (document.title.startsWith(DEMO_TITLE_PREFIX)) document.title = document.title.slice(DEMO_TITLE_PREFIX.length)
    }
  }, [active])
}
