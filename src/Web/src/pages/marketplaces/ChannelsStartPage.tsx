import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useListChannelAccounts } from '@/api/generated/bemaqui'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { ConnectAccountPanel } from './ConnectAccountPanel'
import { ACCOUNTS_ERROR } from './channels'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'

/** Os passos seguintes chegam com as próximas etapas do módulo; aqui ficam visíveis, cinzas, para a pessoa saber o caminho. */
const LATER_STEPS = ['Vincular os anúncios', 'Importar pedidos', 'Enviar estoque', 'Enviar preço (opcional)'] as const

/**
 * Canais de venda → Primeiros passos (MKT-00b1 CA 21, telas §3): nasce com o passo 1, "Conectar a conta", que fica pronto quando há uma conta "Conectada".
 * Os demais passos aparecem cinzas até existirem.
 */
export function ChannelsStartPage() {
  const query = useListChannelAccounts()
  const canConnect = useCan('marketplaces.create')
  const [open, setOpen] = useState(false)
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-10 w-1/2" /><Skeleton className="h-24" /><Skeleton className="h-12" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar os primeiros passos." message={ACCOUNTS_ERROR} onRetry={() => void query.refetch()} />
  const connected = query.data.some((a) => a.status === 'Connected' && a.channelReleased)
  return (
    <>
      <PageHeading title="Primeiros passos" description="O caminho para vender pelo marketplace com o estoque e os pedidos aqui. Nada é enviado ao canal antes de você ligar cada chave." />
      <ol className="space-y-3">
        <li className="rounded-md border border-border bg-card p-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <b className="font-semibold">1 Conectar a conta</b>
            {connected ? <StatusChip tone="ok">Pronto</StatusChip> : <StatusChip tone="info">A fazer</StatusChip>}
          </div>
          <p className="mt-1 text-sm text-muted-foreground">
            {connected
              ? 'Há conta conectada. Você pode conectar outra conta quando quiser.'
              : 'Você será levado ao canal para autorizar. Nada é alterado nos seus anúncios.'}
          </p>
          <div className="mt-3 flex flex-wrap gap-2">
            {canConnect ? <button type="button" className={primary} onClick={() => setOpen(true)}>Conectar conta</button>
              : <p className="text-sm text-muted-foreground">Peça a quem administra o sistema para conectar a conta.</p>}
            {connected ? <Link to="/app/canais/contas" className="inline-flex min-h-11 items-center text-sm font-semibold text-primary">Ver as contas</Link> : null}
          </div>
        </li>
        {LATER_STEPS.map((step, i) => (
          <li key={step} aria-disabled="true" className="rounded-md border border-dashed border-border p-4 text-muted-foreground">
            <b className="font-semibold">{i + 2} {step}</b>
            <p className="mt-1 text-sm">{connected ? 'Chega numa próxima etapa do módulo.' : 'Depois de conectar.'}</p>
          </li>
        ))}
      </ol>
      <ConnectAccountPanel open={open} onOpenChange={setOpen} />
    </>
  )
}

/** Botão "Conectar conta" das listas (só com `marketplaces.create`), com o painel. */
export function ConnectAccountButton() {
  const canConnect = useCan('marketplaces.create')
  const [open, setOpen] = useState(false)
  if (!canConnect) return null
  return (
    <>
      <button type="button" className={primary} onClick={() => setOpen(true)}>Conectar conta</button>
      <ConnectAccountPanel open={open} onOpenChange={setOpen} />
    </>
  )
}
