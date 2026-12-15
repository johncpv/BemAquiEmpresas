import type { ReactNode } from 'react'
import { Aura } from '@/components/ui/aura'
import { MessageRegion } from '@/components/ui/message-region'

/** Telas públicas da plataforma: símbolo e marca do bemaqui (não há tenant) sobre o fundo vivo, e o conteúdo num cartão de vidro. */
export function PlatformCard({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div data-aura="" className="relative isolate flex min-h-dvh flex-col items-center justify-center gap-6 overflow-hidden px-4 py-10">
      <Aura className="absolute inset-0 -z-10" />
      <div aria-label="BemAqui Plataforma" role="img" className="flex flex-col items-center gap-4">
        <img src="/brand/bemaqui-simbolo.png" alt="" className="size-32 drop-shadow-lg sm:size-40" />
        <span className="flex items-end gap-2">
          <img src="/brand/bemaqui-palavra.png" alt="" className="h-7 w-auto" />
          <span className="pb-0.5 font-brand text-xl leading-none text-foreground">plataforma</span>
        </span>
      </div>
      <div className="w-full max-w-sm"><MessageRegion /></div>
      <main id="conteudo" className="w-full max-w-sm rounded-[16px] border border-border bg-card p-6 shadow-sm">
        <h1 className="mb-4 font-display text-[22px] font-bold">{title}</h1>
        {children}
      </main>
    </div>
  )
}
