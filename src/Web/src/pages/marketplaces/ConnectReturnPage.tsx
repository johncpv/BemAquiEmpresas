import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate } from '@tanstack/react-router'
import { useEffect, useRef, useState } from 'react'
import { completeChannelConnection, getListChannelAccountsQueryKey } from '@/api/generated/bemaqui'
import type { ConnectCompleteResponse } from '@/api/generated/model'
import { Skeleton } from '@/components/ui/states'
import { PageHeading } from '@/shell/PageHeading'
import { accountTitle } from './channels'
import { ACTION_LABEL, deniedMessage, MISSING, readReturn, returnProblem, type ReturnProblem } from './connect'
import { IMPORT_ORDERS, TURN_ON, TURN_ON_EFFECT } from './orders'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'

type View = { kind: 'working' } | { kind: 'done'; account: ConnectCompleteResponse } | { kind: 'failed'; problem: ReturnProblem }

/**
 * Volta do canal (MKT-00b1 CA 13, 16 e 21): a tela lê <c>code</c>, <c>state</c> e o canal, limpa o endereço na hora (nada disso fica no histórico) e chama a
 * conclusão com a sessão da pessoa. Uma chamada só: o <c>state</c> é de uso único. Ao concluir, confirma "Conta conectada: {Canal} — {apelido}" e oferece o
 * próximo passo; no erro, diz o que houve e a ação da tabela das telas §5.
 */
export function ConnectReturnPage() {
  const client = useQueryClient()
  const navigate = useNavigate()
  const once = useRef(false)
  const [back] = useState(() => readReturn(window.location.search))
  const [view, setView] = useState<View>(() => back.denied ? { kind: 'failed', problem: { message: deniedMessage(back.error), actions: ['retry'] } }
    : !back.code || !back.state || !back.channel ? { kind: 'failed', problem: { message: MISSING, actions: ['restart'] } } : { kind: 'working' })

  useEffect(() => {
    if (once.current) return
    once.current = true
    window.history.replaceState(window.history.state, '', window.location.pathname)
    if (back.denied || !back.code || !back.state || !back.channel) return
    completeChannelConnection({ channel: back.channel, code: back.code, state: back.state })
      .then(async (account) => {
        setView({ kind: 'done', account })
        await client.invalidateQueries({ queryKey: getListChannelAccountsQueryKey() })
      })
      .catch((e: unknown) => setView({ kind: 'failed', problem: returnProblem(e) }))
  }, [back, client])

  if (view.kind === 'working') {
    return (
      <>
        <PageHeading title="Concluindo a conexão" description="Só um instante: estamos confirmando a autorização com o canal." />
        <div className="space-y-2" aria-busy="true"><Skeleton className="h-16" /><Skeleton className="h-10 w-1/2" /></div>
      </>
    )
  }

  if (view.kind === 'done') {
    const { account } = view
    return (
      <>
        <PageHeading title={account.reauthorized ? 'Conta reautorizada' : 'Conta conectada'} />
        {account.reauthorized ? (
          <section role="status" className="space-y-3 rounded-md border border-border bg-card p-4">
            <p className="font-semibold">Conta reautorizada: {accountTitle({ channelName: account.channelName, name: account.name })}</p>
            <p className="text-sm text-muted-foreground">
              A conta voltou a funcionar com as mesmas chaves e parâmetros de antes. Os Proprietários da empresa receberam um e-mail avisando.
            </p>
            <div className="flex flex-wrap gap-2">
              <Link to="/app/canais/contas/$id" params={{ id: account.accountId }} className={primary}>Abrir a conta</Link>
            </div>
          </section>
        ) : (
        <section role="status" className="space-y-3 rounded-md border border-border bg-card p-4">
          <p className="font-semibold">Conta conectada: {accountTitle({ channelName: account.channelName, name: account.name })}</p>
          <p className="text-sm text-muted-foreground">
            A conta nasceu com tudo desligado: nada é enviado ao canal antes de você ligar cada chave. Os Proprietários da empresa receberam um e-mail avisando da conexão.
          </p>
          <p className="text-sm">"{IMPORT_ORDERS}" está desligada. Ao ligar: {TURN_ON_EFFECT}.
          </p>
          <div className="flex flex-wrap gap-2">
            {/* MKT-01a CA 13: o próximo passo é importar os anúncios da conta; o local de estoque e os primeiros passos seguem ao lado. */}
            <Link to="/app/canais/anuncios" search={{ conta: account.accountId } as never} className={primary}>Importar anúncios</Link>
            {/* MKT-00j1 CA 2: a importação de pedidos nasce desligada; o roteiro oferece ligá-la na aba Parâmetros da conta. */}
            <Link to="/app/canais/contas/$id" params={{ id: account.accountId }} search={{ aba: 'parametros' } as never} className={secondary}>{TURN_ON}</Link>
            <Link to="/app/canais/contas/$id" params={{ id: account.accountId }} className={secondary}>Definir o local de estoque</Link>
            <Link to="/app/canais/inicio" className={secondary}>Ver os primeiros passos</Link>
          </div>
        </section>
        )}
      </>
    )
  }

  const { problem } = view
  const act = (action: (typeof problem.actions)[number]) => {
    if (action === 'open-account' && problem.accountId) void navigate({ to: '/app/canais/contas/$id', params: { id: problem.accountId } })
    else if (action === 'back') void navigate({ to: '/app/canais/contas' })
    else void navigate({ to: '/app/canais/inicio' })
  }
  return (
    <>
      <PageHeading title="A conexão não foi concluída" />
      <section className="space-y-3 rounded-md border border-border bg-card p-4">
        <p role="alert" className="text-sm">{problem.message}</p>
        <div className="flex flex-wrap gap-2">
          {problem.actions.map((a, i) => (
            <button key={a} type="button" className={i === 0 ? primary : secondary} onClick={() => act(a)}>{ACTION_LABEL[a]}</button>
          ))}
        </div>
      </section>
    </>
  )
}
