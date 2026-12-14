import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  authorizeMarketplaceTestUser, createMarketplaceTestUser, getGetMarketplaceTestUsersQueryKey, removeMarketplaceTestUser, resetMarketplaceTestUserOwner,
  useGetMarketplaceTestUsers,
} from '@/api/generated/bemaqui'
import type { MarketplaceAppRow, MarketplaceTestUserCreatedResponse, MarketplaceTestUserRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { KIND_LABEL, LIMIT_TIP, suggestedKind, type TestUserReturn } from './marketplace-test-user-rules'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'rounded-md border border-border px-3 py-2 text-sm font-semibold disabled:opacity-60'
const panel = 'fixed inset-0 z-50 overflow-y-auto bg-popover p-5 text-popover-foreground sm:inset-auto sm:left-1/2 sm:top-[8vh] sm:max-h-[84vh] sm:w-[min(600px,calc(100vw-32px))] sm:-translate-x-1/2 sm:rounded-md sm:border sm:border-border sm:shadow-lg'

function message(e: unknown, fallback: string) {
  return e instanceof ApiError ? e.message : fallback
}

/** "Tirar da lista": o canal removeu o usuário (60 dias sem uso); pede o 2FA. */
function RemoveRow({ channel, user, onDone }: { channel: string; user: MarketplaceTestUserRow; onDone: () => Promise<void> }) {
  const [open, setOpen] = useState(false)
  const [totp, setTotp] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (!open) return <button type="button" className="text-sm font-semibold text-primary" onClick={() => setOpen(true)}>Tirar da lista</button>
  const confirm = async () => {
    setBusy(true)
    setError(null)
    try {
      await removeMarketplaceTestUser(channel, user.id, { totpCode: totp })
      notifySuccess('Tirado da lista')
      setOpen(false)
      await onDone()
    } catch (e) {
      setError(message(e, 'Não foi possível tirar da lista. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <form className="flex flex-wrap items-end gap-2" noValidate onSubmit={(e) => { e.preventDefault(); if (/^\d{6}$/.test(totp)) void confirm() }}>
      <label className="space-y-1 text-sm">Código do 2FA
        <input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} w-28 tabular-nums`} />
      </label>
      <button type="submit" className={secondary} disabled={busy || !/^\d{6}$/.test(totp)}>Tirar da lista</button>
      <button type="button" className="text-sm" onClick={() => { setOpen(false); setTotp(''); setError(null) }}>Voltar</button>
      {error ? <p role="alert" className="w-full text-sm text-crit-ink">{error}</p> : null}
    </form>
  )
}

/** "Trocar conta dona": esquece a conta dona registrada; a próxima autorização registra a nova. Pede o 2FA. */
function ResetOwner({ channel, owner, onDone }: { channel: string; owner: string; onDone: () => Promise<void> }) {
  const [open, setOpen] = useState(false)
  const [totp, setTotp] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (!open) return <button type="button" className="text-sm font-semibold text-primary" onClick={() => setOpen(true)}>Trocar conta dona</button>
  const confirm = async () => {
    setBusy(true)
    setError(null)
    try {
      await resetMarketplaceTestUserOwner(channel, { totpCode: totp })
      notifySuccess('Conta dona esquecida')
      setOpen(false)
      await onDone()
    } catch (e) {
      setError(message(e, 'Não foi possível trocar a conta dona. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <form className="flex flex-wrap items-end gap-2" noValidate onSubmit={(e) => { e.preventDefault(); if (/^\d{6}$/.test(totp)) void confirm() }}>
      <p className="w-full text-sm">A conta {owner} deixa de ser a dona; a próxima autorização registra a nova.</p>
      <label className="space-y-1 text-sm">Código do 2FA
        <input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} w-28 tabular-nums`} />
      </label>
      <button type="submit" className={secondary} disabled={busy || !/^\d{6}$/.test(totp)}>Trocar conta dona</button>
      <button type="button" className="text-sm" onClick={() => { setOpen(false); setTotp(''); setError(null) }}>Voltar</button>
      {error ? <p role="alert" className="w-full text-sm text-crit-ink">{error}</p> : null}
    </form>
  )
}

/**
 * "Usuários de teste" do canal (MKT-000b1): quantos faltam, a lista criada (id, apelido, tipo e data; nunca a senha) e "Criar usuário de teste", que leva à
 * página do canal para a conta dona do aplicativo autorizar. Rascunho, conector sem a capacidade e limite cheio mostram o motivo e não deixam começar.
 */
export function TestUsersDialog({ row }: { row: MarketplaceAppRow }) {
  const [open, setOpen] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const client = useQueryClient()
  const view = useGetMarketplaceTestUsers(row.channel, { query: { enabled: open } })
  const refresh = async () => { await client.invalidateQueries({ queryKey: getGetMarketplaceTestUsersQueryKey(row.channel) }) }
  const start = async () => {
    setBusy(true)
    setError(null)
    try {
      const started = await authorizeMarketplaceTestUser(row.channel)
      window.location.assign(started.authorizationUrl)
    } catch (e) {
      setError(message(e, 'Não foi possível começar. Tente de novo.'))
      setBusy(false)
    }
  }
  const data = view.data
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) setError(null) }}>
      <Dialog.Trigger className={secondary}>Usuários de teste</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className={panel}>
          <Dialog.Title className="text-base font-semibold">Usuários de teste no {row.channelName}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">
            O canal não tem tela para criar usuário de teste: o BemAqui cria pela API, na conta dona do aplicativo. A senha aparece uma única vez.
          </Dialog.Description>
          <div className="mt-3 space-y-3">
            {view.isPending ? <Skeleton className="h-24" /> : null}
            {view.isError ? <ErrorState title="Não foi possível carregar os usuários de teste." onRetry={() => void view.refetch()} /> : null}
            {data && !data.supported ? (
              <EmptyState title={`O ${data.channelName} não cria usuário de teste pelo BemAqui.`} description="Crie no próprio canal, se ele oferecer." />
            ) : null}
            {data && data.supported ? (
              <>
                <p className="text-sm">
                  Faltam <b className="tabular-nums">{data.remaining}</b> de <span className="tabular-nums">{data.limit}</span>{' '}
                  <Dica nome="Limite de usuários de teste" texto={LIMIT_TIP} />
                </p>
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
                  {data.ownerId ? (
                    <>
                      <span>Conta dona do aplicativo: <code className="text-xs">{data.ownerId}</code></span>
                      <ResetOwner channel={row.channel} owner={data.ownerId} onDone={refresh} />
                    </>
                  ) : (
                    <span className="text-muted-foreground">Nenhuma conta dona registrada: a primeira autorização registra a conta que autorizou.</span>
                  )}
                  <Dica nome="Conta dona registrada" texto="Só esta conta cria usuário de teste. Se outra conta autorizar (a de um cliente, por exemplo), o BemAqui recusa sem criar nada." />
                </div>
                {data.blockedReason ? <p role="status" className="rounded-md border border-border bg-muted p-2 text-sm">{data.blockedReason}</p> : null}
                <FormError message={error ?? undefined} />
                <div className="space-y-1">
                  <button type="button" className={primary} disabled={busy || !data.canCreate} onClick={() => void start()}>
                    {busy ? 'Abrindo o canal…' : 'Criar usuário de teste'}
                  </button>
                  <p className="text-xs text-muted-foreground">
                    Você entra no {data.channelName} com a conta dona do aplicativo <Dica nome="Conta dona do aplicativo" texto="A conta do canal em que o aplicativo do BemAqui foi cadastrado. Operador ou colaborador da conta não serve." />,
                    volta para cá, escolhe vendedor ou comprador e confirma com o 2FA.
                  </p>
                </div>
                {data.users.length === 0 ? (
                  <EmptyState title="Nenhum usuário de teste criado." description="Crie um vendedor e um comprador para testar uma venda entre os dois." />
                ) : (
                  <ul className="divide-y divide-border rounded-md border border-border">
                    {data.users.map((u) => (
                      <li key={u.id} className="flex flex-wrap items-center gap-x-4 gap-y-1 p-2 text-sm">
                        <b className="font-semibold">{u.pending ? 'Em criação' : u.nickname}</b>
                        {u.externalUserId ? <code className="text-xs">{u.externalUserId}</code> : null}
                        <span>{KIND_LABEL[u.kind] ?? u.kind}</span>
                        <span className="tabular-nums text-muted-foreground">{formatDateTime(u.createdAt)}</span>
                        <span className="ml-auto"><RemoveRow channel={row.channel} user={u} onDone={refresh} /></span>
                      </li>
                    ))}
                  </ul>
                )}
              </>
            ) : null}
          </div>
          <div className="mt-4 flex justify-end"><Dialog.Close className={secondary}>Fechar</Dialog.Close></div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function CopyLine({ label, value }: { label: string; value: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="flex items-center gap-2">
        <code className="min-w-0 flex-1 break-all rounded-sm bg-muted px-2 py-1 text-xs">{value}</code>
        <button type="button" className={secondary} aria-label={`Copiar ${label.toLowerCase()}`}
          onClick={async () => { await navigator.clipboard?.writeText(value); setCopied(true) }}>{copied ? 'Copiado' : 'Copiar'}</button>
      </dd>
    </div>
  )
}

/**
 * A volta do canal (MKT-000b1): escolhe o tipo (sugerido), confirma com o 2FA e mostra o apelido e a senha <b>uma única vez</b>, com "Copiar" e o aviso. A
 * senha fica só no estado deste diálogo (nunca no cache) e some ao fechar; o diálogo só fecha depois de "Guardei a senha".
 */
export function TestUserReturnDialog({ back, channelName, onClose }: { back: TestUserReturn; channelName: string; onClose: () => void }) {
  const client = useQueryClient()
  const view = useGetMarketplaceTestUsers(back.channel, { query: { enabled: !back.error } })
  const [kind, setKind] = useState<'seller' | 'buyer' | null>(null)
  const [totp, setTotp] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [created, setCreated] = useState<MarketplaceTestUserCreatedResponse | null>(null)
  const [kept, setKept] = useState(false)
  const chosen = kind ?? suggestedKind(view.data?.users)
  const create = async () => {
    if (!back.code || !back.state) return
    setBusy(true)
    setError(null)
    try {
      const result = await createMarketplaceTestUser(back.channel, { code: back.code, state: back.state, kind: chosen, totpCode: totp })
      setCreated(result)
      notifySuccess('Usuário de teste criado')
      await client.invalidateQueries({ queryKey: getGetMarketplaceTestUsersQueryKey(back.channel) })
    } catch (e) {
      setError(message(e, 'Não foi possível criar o usuário de teste. Tente de novo.'))
    } finally {
      setBusy(false)
    }
  }
  const closable = !created || kept
  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o && closable) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content role={created ? 'alertdialog' : 'dialog'} className={panel} onPointerDownOutside={(e) => e.preventDefault()}
          onEscapeKeyDown={(e) => { if (!closable) e.preventDefault() }}>
          {back.error ? (
            <>
              <Dialog.Title className="text-base font-semibold">Autorização não concluída</Dialog.Title>
              <Dialog.Description className="mt-1 text-sm">
                {back.error === 'access_denied' ? `A autorização foi recusada no ${channelName}.` : `O ${channelName} não concluiu a autorização.`} Nada foi criado. Comece de novo em "Usuários de teste".
              </Dialog.Description>
              <div className="mt-4 flex justify-end"><button type="button" className={primary} onClick={onClose}>Fechar</button></div>
            </>
          ) : created ? (
            <>
              <Dialog.Title className="text-base font-semibold">Guarde agora; não aparece de novo</Dialog.Title>
              <Dialog.Description className="mt-1 text-sm text-muted-foreground">
                O {channelName} não mostra a senha depois e não há como recuperar: se perder, crie outro usuário de teste.
              </Dialog.Description>
              <dl className="mt-3 space-y-2 text-sm">
                <div><dt className="text-xs text-muted-foreground">Tipo</dt><dd>{KIND_LABEL[created.kind] ?? created.kind}</dd></div>
                <CopyLine label="Apelido" value={created.nickname} />
                <CopyLine label="Senha" value={created.password} />
                <div><dt className="text-xs text-muted-foreground">Id no canal</dt><dd><code className="text-xs">{created.externalUserId}</code></dd></div>
              </dl>
              <p className="mt-2 text-sm">A conta <code className="text-xs">{created.ownerId}</code> autorizou.</p>
              {created.warning ? <p role="alert" className="mt-2 rounded-md border border-border bg-muted p-2 text-sm">{created.warning}</p> : null}
              <p className="mt-2 text-sm">
                Faltam <b className="tabular-nums">{created.remaining}</b>.{' '}
                {created.kind === 'seller' ? 'Próximo passo: crie um comprador para testar uma venda entre os dois.' : 'Use este comprador para comprar um anúncio de teste do vendedor de teste.'}
              </p>
              <label className="mt-3 flex items-center gap-2 text-sm font-medium">
                <input type="checkbox" checked={kept} onChange={(e) => setKept(e.target.checked)} />
                Guardei a senha
              </label>
              <div className="mt-4 flex justify-end"><button type="button" className={primary} disabled={!kept} onClick={onClose}>Concluir</button></div>
            </>
          ) : (
            <>
              <Dialog.Title className="text-base font-semibold">Criar usuário de teste no {channelName}</Dialog.Title>
              <Dialog.Description className="mt-1 text-sm text-muted-foreground">
                {view.data?.ownerId
                  ? `Só a conta ${view.data.ownerId} (a dona do aplicativo) cria; outra conta é recusada sem criar nada.`
                  : 'A conta que autorizou passa a ser a dona do aplicativo.'}{' '}
                Escolha o tipo e confirme com o 2FA: o {channelName} cria o usuário e a senha aparece uma única vez.
              </Dialog.Description>
              <form className="mt-3 space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); if (/^\d{6}$/.test(totp)) void create() }}>
                <FormError message={error ?? undefined} />
                <fieldset className="space-y-1 text-sm">
                  <legend className="font-medium">Tipo <Dica nome="Tipo do usuário de teste" texto="O canal não distingue: é só para você lembrar qual usuário vende e qual compra. Teste a venda entre um vendedor e um comprador de teste." /></legend>
                  {(['seller', 'buyer'] as const).map((k) => (
                    <label key={k} className="mr-4 inline-flex items-center gap-2">
                      <input type="radio" name="kind" value={k} checked={chosen === k} onChange={() => setKind(k)} />{KIND_LABEL[k]}
                    </label>
                  ))}
                </fieldset>
                <label className="block space-y-1 text-sm">Código do 2FA
                  <input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} />
                </label>
                <div className="flex justify-end gap-2 pt-2">
                  <button type="button" className={secondary} onClick={onClose}>Voltar</button>
                  <button type="submit" className={primary} disabled={busy || !/^\d{6}$/.test(totp)}>{busy ? 'Criando…' : 'Criar usuário de teste'}</button>
                </div>
              </form>
            </>
          )}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
