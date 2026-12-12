import { cn } from '@/lib/utils'

const SIZES = { sm: 'size-[34px] rounded-[8px] text-[15px]', lg: 'size-16 rounded-[14px] text-[26px]' } as const

/** Marca do tenant (CAD-06 CA 5): o logo publicado, ou a inicial do nome enquanto não houver logo. `lg` é o da tela de entrada. */
export function TenantMark({ name, logoUrl, size = 'sm' }: { name: string; logoUrl?: string | null; size?: keyof typeof SIZES }) {
  if (logoUrl) {
    return <img src={logoUrl} alt="" aria-hidden="true" className={cn(SIZES[size], 'bg-card object-contain')} />
  }

  return (
    <span aria-hidden="true" className={cn(SIZES[size], 'grid place-items-center bg-signal font-display font-extrabold text-signal-foreground font-widest')}>
      {name.charAt(0).toUpperCase()}
    </span>
  )
}
