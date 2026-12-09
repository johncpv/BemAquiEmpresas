import type { ReactNode } from 'react'
import { useGetTenantPublicContext } from '@/api/generated/bemaqui'
import { TenantMark } from '@/shell/TenantMark'
import { ThemeToggle } from '@/theme/ThemeToggle'
import { Aura } from '@/components/ui/aura'
import { MessageRegion } from '@/components/ui/message-region'

/** Telas sem dock (FND-04): marca do tenant (rota pública de contexto, ADR 0009) e o conteúdo num cartão. */
export function AuthLayout({ title, children }: { title: string; children: ReactNode }) {
  const tenant = useGetTenantPublicContext({ query: { retry: false, staleTime: Infinity } })
  const name = tenant.data?.name ?? 'BemAqui Empresas'
  return (
    <div data-aura="" className="relative isolate flex min-h-dvh flex-col items-center justify-center gap-6 overflow-hidden px-4 py-10">
      <Aura className="absolute inset-0 -z-10" />
      <p aria-label="bemaqui prumo" className="flex items-end gap-2">
        <img src="/brand/bemaqui-laranja.png" alt="" className="h-8 w-auto" />
        <span aria-hidden="true" className="pb-0.5 font-brand text-2xl leading-none text-foreground">prumo</span>
      </p>
      <div className="flex items-center gap-2.5">
        <TenantMark name={name} logoUrl={tenant.data?.logoUrl} />
        <b className="font-display text-[17px] font-bold font-wider">{name}</b>
      </div>
      <div className="w-full max-w-sm"><MessageRegion /></div>
      <main id="conteudo" className="w-full max-w-sm rounded-md border border-border bg-card p-6 shadow-sm">
        <h1 className="mb-4 text-[22px] font-bold">{title}</h1>
        {children}
      </main>
      <ThemeToggle />
    </div>
  )
}
