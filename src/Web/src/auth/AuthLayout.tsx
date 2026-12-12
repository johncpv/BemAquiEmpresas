import type { ReactNode } from 'react'
import { useGetTenantPublicContext } from '@/api/generated/bemaqui'
import { TenantMark } from '@/shell/TenantMark'
import { ThemeToggle } from '@/theme/ThemeToggle'
import { MessageRegion } from '@/components/ui/message-region'

/**
 * Telas sem dock (FND-04), no desenho "empresa em primeiro": bemaqui prumo é a plataforma (assina no topo e no rodapé) e a empresa
 * (rota pública de contexto, ADR 0009) é quem está entrando, com a marca dela grande no cartão. Em tela larga, a personagem da
 * marca sai de um arco laranja à direita; é decoração (alt vazio) e some abaixo de 1024 px.
 */
export function AuthLayout({ title, children }: { title: string; children: ReactNode }) {
  const tenant = useGetTenantPublicContext({ query: { retry: false, staleTime: Infinity } })
  const name = tenant.data?.name ?? 'BemAqui Empresas'
  // Na entrada simples o cartão já diz tudo (a empresa e o botão "Entrar"): o título fica só para leitor de tela e para o foco.
  const login = title === 'Entrar'
  return (
    <div className="relative isolate flex min-h-dvh flex-col overflow-hidden bg-background">
      <div aria-hidden="true" className="pointer-events-none absolute -right-[16vw] -top-[14vh] -z-10 hidden h-[128vh] w-[58vw] rounded-full bg-brand lg:block" />
      <img src="/brand/avatar.webp" alt="" className="pointer-events-none absolute bottom-0 right-[2vw] -z-10 hidden h-[86vh] max-h-[920px] w-auto select-none lg:block" />
      <header className="px-6 pt-6 sm:px-10 sm:pt-8">
        <p aria-label="bemaqui prumo" className="flex items-end gap-2">
          <img src="/brand/bemaqui-laranja.png" alt="" className="h-7 w-auto" />
          <span aria-hidden="true" className="pb-0.5 font-brand text-xl leading-none text-foreground">prumo</span>
        </p>
      </header>
      <div className="flex flex-1 flex-col justify-center gap-4 px-4 py-8 sm:px-10 lg:w-[56%] lg:items-center">
        <div className="mx-auto w-full max-w-md lg:mx-0"><MessageRegion /></div>
        <main id="conteudo" className="mx-auto w-full max-w-md rounded-[20px] border border-border bg-card p-6 shadow-[var(--shadow-card)] sm:p-8 lg:mx-0">
          <div className="mb-5 flex flex-col items-start gap-3">
            <TenantMark name={name} logoUrl={tenant.data?.logoUrl} size="lg" />
            <p>
              <span className="block text-xs text-muted-foreground">{login ? 'Bem-vindo de volta' : 'Acesso de'}</span>
              <b className="block font-display text-2xl font-semibold leading-tight">{name}</b>
            </p>
          </div>
          <h1 className={login ? 'sr-only' : 'mb-4 font-display text-[22px] font-bold'}>{title}</h1>
          {children}
        </main>
      </div>
      <footer className="flex flex-wrap items-center gap-x-4 gap-y-3 px-6 pb-6 sm:px-10 sm:pb-8">
        <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
          Sua empresa usa a plataforma
          <img src="/brand/bemaqui-laranja.png" alt="bemaqui prumo" className="h-4 w-auto" />
        </p>
        <ThemeToggle />
      </footer>
    </div>
  )
}
