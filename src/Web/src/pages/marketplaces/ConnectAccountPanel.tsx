import { Lock } from 'lucide-react'
import { useState } from 'react'
import { startChannelConnection, useListConnectChannels } from '@/api/generated/bemaqui'
import type { ConnectChannelOption } from '@/api/generated/model'
import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton, EmptyState } from '@/components/ui/states'
import { NOT_RELEASED_REASON } from './channels'
import { APP_NOT_READY, beforeYouGo, cardHint, goTo, navigation, OTHER_SYSTEM_WARNING, returnProblem, SMALL_SCREEN_HINT, WHAT_IT_DOES } from './connect'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'

/**
 * Painel "Conectar conta" (MKT-00b1 CA 20, telas §5): 1 escolher o canal (cadeado no canal não liberado); 2 "Antes de ir", com o que o sistema fará e o
 * botão "Ir para o {canal}" (o 2FA no ato é pedido pelo próprio cliente da API); 3 a volta, na tela `/app/canais/contas/retorno`.
 */
export function ConnectAccountPanel({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const [chosen, setChosen] = useState<ConnectChannelOption | null>(null)
  const close = (next: boolean) => {
    if (!next) setChosen(null)
    onOpenChange(next)
  }
  return (
    <SidePanel open={open} onOpenChange={close} title="Conectar conta"
      description={chosen ? `Passo 2 de 3: antes de ir ao ${chosen.name}` : 'Passo 1 de 3: escolha o canal'}>
      <p className="mb-3 text-xs text-muted-foreground md:hidden">{SMALL_SCREEN_HINT}</p>
      {chosen ? <BeforeYouGo channel={chosen} onBack={() => setChosen(null)} /> : open ? <ChooseChannel onChoose={setChosen} /> : null}
    </SidePanel>
  )
}

function ChooseChannel({ onChoose }: { onChoose: (c: ConnectChannelOption) => void }) {
  const query = useListConnectChannels()
  if (query.isPending) return <div className="space-y-2" aria-busy="true"><Skeleton className="h-16" /><Skeleton className="h-16" /></div>
  if (query.isError || !query.data) return <ErrorState title="Não foi possível carregar os canais." message="Tente de novo em instantes." onRetry={() => void query.refetch()} />
  if (query.data.length === 0) {
    return <EmptyState title="Nenhum canal disponível nesta versão." description="Os canais de venda chegam em etapas. Quando o primeiro estiver pronto, ele aparece aqui." />
  }
  return (
    <ul className="space-y-2" aria-label="Canais de venda">
      {query.data.map((c) => (
        <li key={c.channel} className="rounded-md border border-border bg-card p-3">
          <div className="flex items-center justify-between gap-3">
            <b className="flex items-center gap-2 font-semibold">
              {!c.released ? <Lock aria-hidden="true" className="size-4 text-muted-foreground" /> : null}
              {c.name}
            </b>
            {c.released && c.available ? <button type="button" className={primary} onClick={() => onChoose(c)}>Escolher</button> : null}
          </div>
          {!c.released ? <p className="mt-1 text-sm text-muted-foreground">{NOT_RELEASED_REASON}</p> : null}
          {c.released && c.available ? <p className="mt-1 text-sm text-muted-foreground">{cardHint(c.name)}</p> : null}
          {c.released && !c.available ? <p className="mt-1 text-sm text-muted-foreground">{APP_NOT_READY(c.name)}</p> : null}
        </li>
      ))}
    </ul>
  )
}

function BeforeYouGo({ channel, onBack }: { channel: ConnectChannelOption; onBack: () => void }) {
  const [otherSystem, setOtherSystem] = useState<'sim' | 'nao' | 'nao-sei' | ''>('')
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const go = async () => {
    setBusy(true)
    setProblem(null)
    try {
      const started = await startChannelConnection({ channel: channel.channel })
      const url = new URL(started.authorizationUrl)
      if (url.protocol !== 'https:') throw new Error('url')
      navigation.assign(url.toString())
    } catch (e) {
      setProblem(returnProblem(e).message)
      setBusy(false)
    }
  }
  return (
    <div className="space-y-4">
      <p className="text-sm">{beforeYouGo(channel.name)}</p>
      <section aria-label="O que o sistema fará" className="space-y-1">
        <h3 className="text-sm font-semibold">O que o sistema fará</h3>
        <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
          {WHAT_IT_DOES.map((t) => <li key={t}>{t}</li>)}
        </ul>
      </section>
      <fieldset className="space-y-2">
        <legend className="text-sm font-semibold">Outro sistema atualiza o estoque desta conta?</legend>
        <div className="flex flex-wrap gap-3 text-sm">
          {([['sim', 'Sim'], ['nao', 'Não'], ['nao-sei', 'Não sei']] as const).map(([value, label]) => (
            <label key={value} className="inline-flex min-h-11 items-center gap-2">
              <input type="radio" name="outro-sistema" value={value} checked={otherSystem === value} onChange={() => setOtherSystem(value)} />
              {label}
            </label>
          ))}
        </div>
        {otherSystem === 'sim' || otherSystem === 'nao-sei' ? <p role="note" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">{OTHER_SYSTEM_WARNING}</p> : null}
      </fieldset>
      {problem ? <p role="alert" className="rounded-md bg-crit-soft p-2 text-sm text-crit-ink">{problem}</p> : null}
      <div className="flex flex-wrap justify-end gap-2">
        <button type="button" className={secondary} onClick={onBack} disabled={busy}>Voltar</button>
        <button type="button" className={primary} onClick={() => void go()} disabled={busy}>{busy ? 'Abrindo…' : goTo(channel.name)}</button>
      </div>
    </div>
  )
}
