import { Link } from '@tanstack/react-router'
import { useGetChannelHealthSummary } from '@/api/generated/bemaqui'
import type { HealthSummaryItem } from '@/api/generated/model'
import { StatusChip } from '@/components/ui/status-chip'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { chipLook, HEALTH_EMPTY, HEALTH_ERROR, reasonText } from './health'

/** Chip único da conta, com ícone e texto (CA 2: nunca só cor). */
export function HealthChipView({ chip }: { chip: string }) {
  const { tone, label, Icon } = chipLook(chip)
  return <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
}

/** Uma linha por conta: o chip, o nome e a frase do motivo, na mesma ordem em qualquer largura (CA 13: chip e frase no topo). */
export function HealthSummaryRows({ items }: { items: HealthSummaryItem[] }) {
  return (
    <ul className="space-y-2">
      {items.map((a) => (
        <li key={a.accountId} className="flex flex-col gap-1 rounded-md border border-border bg-card p-3 sm:flex-row sm:items-center sm:gap-3">
          <HealthChipView chip={a.chip} />
          <div className="min-w-0">
            <Link to="/app/canais/contas/$id" params={{ id: a.accountId }} className="font-semibold text-primary hover:underline">{a.channelName} — {a.name}</Link>
            <p className="text-sm text-muted-foreground">{reasonText(a)}</p>
          </div>
        </li>
      ))}
    </ul>
  )
}

/**
 * O resumo de saúde por conta, com os seus próprios estados (carregando, vazio, erro). Serve a tela da Saúde (`link` falso) e o cartão fixo da Visão geral
 * (`link` verdadeiro, com "Ver a saúde da integração"). Erro daqui não derruba os outros blocos da tela (CA 5).
 */
export function HealthSummary({ link }: { link?: boolean }) {
  const query = useGetChannelHealthSummary()
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-16" /><Skeleton className="h-16" /></div>
  if (query.isError) return <ErrorState title="Não foi possível ler a saúde da integração" message={HEALTH_ERROR} onRetry={() => void query.refetch()} />
  if (query.data.length === 0) {
    return <EmptyState title={HEALTH_EMPTY} action={<Link to="/app/canais/contas" className="rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">Conectar conta</Link>} />
  }
  return (
    <div className="space-y-3">
      <HealthSummaryRows items={query.data} />
      {link ? <Link to="/app/canais/saude" className="inline-block text-sm font-semibold text-primary">Ver a saúde da integração</Link> : null}
    </div>
  )
}
