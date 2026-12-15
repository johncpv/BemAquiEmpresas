import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import {
  completeMarketplaceAppSecretRotation, getListMarketplaceAppsQueryKey, lookupMarketplaceSeller, releaseMarketplaceSeller, resumeMarketplaceApp,
  rotateMarketplaceAppSecret, saveMarketplaceApp, useListMarketplaceApps,
} from '@/api/generated/bemaqui'
import type { MarketplaceAppRow, MarketplaceSellerLookup } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { applyServerErrors, inputClass, useZodForm } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { z } from '@/lib/zod'
import { PageHeading } from '@/shell/PageHeading'
import { readTestUserReturn } from './marketplace-test-user-rules'
import { TestUserReturnDialog, TestUsersDialog } from './MarketplaceTestUsers'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'

const STATUS: Record<string, { label: string; tone: 'ok' | 'warn' | 'info' | 'neutral' | 'crit' }> = {
  Draft: { label: 'Rascunho', tone: 'neutral' },
  Testing: { label: 'Em teste', tone: 'info' },
  Active: { label: 'Ativo', tone: 'ok' },
  Paused: { label: 'Pausado', tone: 'warn' },
  Suspended: { label: 'Suspenso', tone: 'crit' },
}

const appSchema = z.object({
  channel: z.string().trim().regex(/^[a-z][a-z0-9]{1,31}$/, 'Use o código do canal: letras minúsculas e números, começando por letra.'),
  clientId: z.string().trim().min(1, 'Informe o client_id do aplicativo.'),
  secret: z.string(),
  redirectUri: z.string().trim().min(1, 'Informe a URL de retorno.'),
  status: z.string().min(1, 'Escolha a situação.'),
  pkceExceptionReason: z.string(),
  totpCode: z.string().trim().regex(/^\d{6}$/, 'Informe os 6 números do app autenticador.'),
})

/** "Salvar aplicativo" (MKT-00b1 CA 3 e 10): o segredo é só de entrada (vazio mantém o gravado) e nunca volta. */
function AppDialog({ row, onDone }: { row?: MarketplaceAppRow; onDone: () => Promise<void> }) {
  const [open, setOpen] = useState(false)
  const form = useZodForm(appSchema, {
    defaultValues: {
      channel: row?.channel ?? '', clientId: row?.clientId ?? '', secret: '', redirectUri: row?.redirectUri ?? '', status: row?.status ?? 'Draft',
      pkceExceptionReason: row?.pkceExceptionReason ?? '', totpCode: '',
    },
  })
  const { errors } = form.formState
  const channel = form.watch('channel')
  const submit = form.handleSubmit(async (v) => {
    try {
      await saveMarketplaceApp(v.channel, {
        clientId: v.clientId, secret: v.secret || null, redirectUri: v.redirectUri, status: v.status, pkceExceptionReason: v.pkceExceptionReason || null,
        maxAccessLifetimeSeconds: row?.maxAccessLifetimeSeconds ?? null, maxRefreshLifetimeSeconds: row?.maxRefreshLifetimeSeconds ?? null, totpCode: v.totpCode,
        version: row?.version ?? 0,
      })
      setOpen(false)
      form.reset({ ...v, secret: '', totpCode: '' })
      notifySuccess('Aplicativo salvo')
      await onDone()
    } catch (e) {
      applyServerErrors(form, e)
    }
  })
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) form.reset() }}>
      <Dialog.Trigger className={row ? secondary : primary}>{row ? 'Editar' : 'Cadastrar aplicativo'}</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-[6vh] z-50 max-h-[88vh] w-[min(560px,calc(100vw-32px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">{row ? `Aplicativo no ${row.channelName}` : 'Cadastrar aplicativo do canal'}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">
            O segredo entra aqui e nunca volta para a tela. Deixe em branco para manter o que está gravado.
          </Dialog.Description>
          <form onSubmit={(e) => void submit(e)} noValidate className="mt-3 space-y-3">
            <FormError message={errors.root?.server?.message} />
            <Field label="Canal" hint="O código do canal no sistema." error={errors.channel?.message}>
              {(p) => <input {...p} {...form.register('channel')} disabled={!!row} autoComplete="off" className={inputClass} />}
            </Field>
            <Field label="client_id" error={errors.clientId?.message}>
              {(p) => <input {...p} {...form.register('clientId')} autoComplete="off" spellCheck={false} className={`${inputClass} font-mono`} />}
            </Field>
            <Field label="Segredo do aplicativo" hint={row?.secretConfigured ? `Configurado${row.secretUpdatedAt ? ` em ${formatDateTime(row.secretUpdatedAt)}` : ''}. Preencha só para trocar.` : 'Ainda não configurado.'} error={errors.secret?.message}>
              {(p) => <input {...p} {...form.register('secret')} type="password" autoComplete="new-password" spellCheck={false} className={inputClass} />}
            </Field>
            <Field label="URL de retorno" hint={channel ? `Use https://integracoes.bemaquiapp.com.br/oauth/${channel}/callback.` : 'https, no host de integrações da plataforma.'} error={errors.redirectUri?.message}>
              {(p) => <input {...p} {...form.register('redirectUri')} autoComplete="off" spellCheck={false} className={`${inputClass} font-mono text-xs`} />}
            </Field>
            <Field label="Situação" error={errors.status?.message}>
              {(p) => (
                <select {...p} {...form.register('status')} className={inputClass}>
                  {Object.entries(STATUS).map(([value, s]) => <option key={value} value={value}>{s.label}</option>)}
                </select>
              )}
            </Field>
            <Field label="Exceção de PKCE (motivo)" hint="Só quando o conector do canal não usa PKCE: sem o motivo, o aplicativo não fica ativo." error={errors.pkceExceptionReason?.message}>
              {(p) => <textarea {...p} {...form.register('pkceExceptionReason')} rows={2} className={inputClass} />}
            </Field>
            <Field label="Código do 2FA" hint="Os 6 números do seu app autenticador." error={errors.totpCode?.message}>
              {(p) => <input {...p} {...form.register('totpCode')} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} />}
            </Field>
            <div className="flex justify-end gap-2 pt-2">
              <Dialog.Close className={secondary}>Voltar</Dialog.Close>
              <button type="submit" disabled={form.formState.isSubmitting} className={primary}>{form.formState.isSubmitting ? 'Salvando…' : 'Salvar aplicativo'}</button>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

type AppAction = 'rotate' | 'complete' | 'resume'

const ACTION_TEXT: Record<AppAction, { verb: string; done: string; title: string; description: string }> = {
  rotate: {
    verb: 'Trocar segredo', done: 'Segredo trocado', title: 'Trocar o segredo do aplicativo',
    description: 'Gere o segredo novo no canal e cole aqui. O anterior continua aceito por alguns dias, até você concluir a troca; nenhuma conta precisa reautorizar.',
  },
  complete: {
    verb: 'Concluir a troca', done: 'Troca concluída', title: 'Concluir a troca do segredo',
    description: 'O segredo anterior deixa de ser usado. Conclua só depois de revogar o anterior no canal.',
  },
  resume: {
    verb: 'Retomar', done: 'Aplicativo retomado', title: 'Retomar o aplicativo',
    description: 'As renovações e as chamadas deste canal voltam para todas as empresas. Retome só depois de corrigir a causa da pausa.',
  },
}

/** "Trocar segredo", "Concluir a troca" e "Retomar" (MKT-00b2 CA 10 a 13): 2FA no corpo; o segredo é só de entrada e nunca volta. Tela cheia a 400 px. */
function AppStepUp({ row, action, onDone }: { row: MarketplaceAppRow; action: AppAction; onDone: () => Promise<void> }) {
  const text = ACTION_TEXT[action]
  const [open, setOpen] = useState(false)
  const [secret, setSecret] = useState('')
  const [totp, setTotp] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const reset = () => { setSecret(''); setTotp(''); setError(null) }
  const confirm = async () => {
    setBusy(true)
    setError(null)
    try {
      if (action === 'rotate') await rotateMarketplaceAppSecret(row.channel, { secret, totpCode: totp })
      else if (action === 'complete') await completeMarketplaceAppSecretRotation(row.channel, { totpCode: totp })
      else await resumeMarketplaceApp(row.channel, { totpCode: totp })
      setOpen(false)
      reset()
      notifySuccess(text.done)
      await onDone()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const ready = /^\d{6}$/.test(totp) && (action !== 'rotate' || secret.length > 0)
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) reset() }}>
      <Dialog.Trigger className={secondary}>{text.verb}</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed inset-0 z-50 overflow-y-auto bg-popover p-5 text-popover-foreground sm:inset-auto sm:left-1/2 sm:top-[10vh] sm:max-h-[80vh] sm:w-[min(520px,calc(100vw-32px))] sm:-translate-x-1/2 sm:rounded-md sm:border sm:border-border sm:shadow-lg">
          <Dialog.Title className="text-base font-semibold">{text.title} no {row.channelName}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">{text.description}</Dialog.Description>
          <form className="mt-3 space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); if (ready) void confirm() }}>
            <FormError message={error ?? undefined} />
            {action === 'rotate' ? (
              <label className="block space-y-1 text-sm">Segredo novo do aplicativo
                <input value={secret} onChange={(e) => setSecret(e.target.value)} type="password" autoComplete="new-password" spellCheck={false} className={inputClass} />
              </label>
            ) : null}
            <label className="block space-y-1 text-sm">Código do 2FA
              <input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} />
            </label>
            <div className="flex justify-end gap-2 pt-2">
              <Dialog.Close className={secondary}>Voltar</Dialog.Close>
              <button type="submit" disabled={busy || !ready} className={primary}>{busy ? 'Aguarde…' : text.verb}</button>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function AppCard({ row, refresh }: { row: MarketplaceAppRow; refresh: () => Promise<void> }) {
  const status = STATUS[row.status] ?? { label: row.status, tone: 'neutral' as const }
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-2">
        <b className="font-semibold">{row.channelName}</b>
        <StatusChip tone={status.tone}>{status.label}</StatusChip>
        {!row.connectorRegistered ? <StatusChip tone="warn">Sem conector nesta versão</StatusChip> : null}
        {row.pauseReason ? <StatusChip tone="crit">pausado: {row.pauseReason}</StatusChip> : null}
        <span className="ml-auto flex flex-wrap gap-2">
          {row.pauseReason ? <AppStepUp row={row} action="resume" onDone={refresh} /> : null}
          {row.secretConfigured ? <AppStepUp row={row} action="rotate" onDone={refresh} /> : null}
          {row.previousSecretUntil ? <AppStepUp row={row} action="complete" onDone={refresh} /> : null}
          {row.connectorRegistered ? <TestUsersDialog row={row} /> : null}
          <AppDialog row={row} onDone={refresh} />
        </span>
      </div>
      <dl className="mt-2 grid gap-x-6 gap-y-1 text-sm text-muted-foreground sm:grid-cols-2">
        <div>client_id <code className="text-xs text-foreground">{row.clientId}</code></div>
        <div>Segredo {row.secretConfigured ? 'configurado' : 'não configurado'}</div>
        <div>PKCE {row.connectorSupportsPkce ? 'no conector' : row.pkceExceptionReason ? 'com exceção registrada' : 'ausente, sem exceção'}</div>
        {row.previousSecretUntil ? <div>Troca do segredo em andamento: o anterior vale até <span className="tabular-nums text-foreground">{formatDateTime(row.previousSecretUntil)}</span></div> : null}
        {row.pausedAt ? <div>Pausado em <span className="tabular-nums text-foreground">{formatDateTime(row.pausedAt)}</span></div> : null}
        {row.updatedAt ? <div>Atualizado em <span className="tabular-nums text-foreground">{formatDateTime(row.updatedAt)}</span></div> : null}
      </dl>
    </li>
  )
}

/** "Liberar vendedor" (MKT-00b1 CA 19): procura no índice, mostra só canal, vendedor e empresa atual; libera com motivo e 2FA. */
function ReleaseSeller() {
  const [channel, setChannel] = useState('')
  const [sellerId, setSellerId] = useState('')
  const [found, setFound] = useState<MarketplaceSellerLookup | null>(null)
  const [reason, setReason] = useState('')
  const [totp, setTotp] = useState('')
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const lookup = async () => {
    setBusy(true)
    setMessage(null)
    setFound(null)
    try {
      setFound(await lookupMarketplaceSeller({ channel: channel.trim(), sellerId: sellerId.trim() }))
    } catch (e) {
      setMessage(e instanceof ApiError && e.status === 404 ? 'Nenhuma empresa ativa com este vendedor neste canal.' : 'Não foi possível procurar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const release = async () => {
    if (!found) return
    setBusy(true)
    setMessage(null)
    try {
      const result = await releaseMarketplaceSeller({ channel: found.channel, sellerId: found.sellerId, reason, totpCode: totp })
      notifySuccess('Vendedor liberado')
      setMessage(result.accountReleased ? 'Liberado. A conta antiga foi desconectada e os Proprietários foram avisados.' : 'Liberado. A desconexão da conta antiga termina em instantes.')
      setFound(null)
      setReason('')
      setTotp('')
    } catch (e) {
      setMessage(e instanceof ApiError ? e.message : 'Não foi possível liberar. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <section aria-label="Liberar vendedor" className="space-y-3 rounded-md border border-border bg-card p-4">
      <h2 className="text-base font-semibold">Liberar vendedor</h2>
      <p className="text-sm text-muted-foreground">Use só quando a empresa antiga não usa mais o sistema, ou a conexão falhou no meio. Siga o procedimento antes de liberar.</p>
      <div className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
        <label className="space-y-1 text-sm">Canal<input value={channel} onChange={(e) => setChannel(e.target.value)} autoComplete="off" className={inputClass} /></label>
        <label className="space-y-1 text-sm">Vendedor no canal<input value={sellerId} onChange={(e) => setSellerId(e.target.value)} autoComplete="off" className={`${inputClass} font-mono`} /></label>
        <button type="button" className={secondary} disabled={busy || !channel || !sellerId} onClick={() => void lookup()}>Procurar</button>
      </div>
      {found ? (
        <div className="space-y-3 rounded-md border border-border p-3">
          <p className="text-sm">
            <b>{found.channel}</b> · vendedor <code className="text-xs">{found.sellerId}</code> · empresa atual <b>{found.tenantName}</b> ({found.tenantKey}) desde{' '}
            <span className="tabular-nums">{formatDateTime(found.since)}</span>
          </p>
          <label className="block space-y-1 text-sm">Motivo (fica na auditoria)<textarea value={reason} onChange={(e) => setReason(e.target.value)} rows={2} className={inputClass} /></label>
          <label className="block space-y-1 text-sm">Código do 2FA<input value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} /></label>
          <button type="button" className={primary} disabled={busy || reason.trim().length < 10 || !/^\d{6}$/.test(totp)} onClick={() => void release()}>Liberar vendedor</button>
        </div>
      ) : null}
      {message ? <p role="status" className="text-sm">{message}</p> : null}
    </section>
  )
}

/** Plataforma → Canais de venda (MKT-00b1): o aplicativo do ERP em cada canal e a liberação de vendedor preso no índice. */
export function PlatformMarketplacesPage() {
  const client = useQueryClient()
  const page = useListMarketplaceApps()
  const refresh = async () => { await client.invalidateQueries({ queryKey: getListMarketplaceAppsQueryKey() }) }
  // MKT-000b1: a volta da autorização do dono do aplicativo ("Criar usuário de teste"). O código sai do endereço na hora (não fica no histórico).
  const [back, setBack] = useState(() => readTestUserReturn(window.location.search))
  useEffect(() => {
    if (back) window.history.replaceState(window.history.state, '', window.location.pathname)
  }, [back])
  return (
    <>
      <PageHeading title="Canais de venda" description="O aplicativo do BemAqui em cada canal de venda e a liberação de vendedor."
        actions={<><Link to="/plataforma/canais-de-venda/origens" className={secondary}>Origens confiáveis</Link><AppDialog onDone={refresh} /></>} />
      <div className="space-y-6">
        {page.isPending ? <Skeleton className="h-40" /> : null}
        {page.isError ? <ErrorState title="Não foi possível carregar os aplicativos dos canais." onRetry={() => void page.refetch()} /> : null}
        {page.data && page.data.length === 0 ? (
          <EmptyState title="Nenhum aplicativo cadastrado." description="Cadastre o aplicativo do BemAqui no canal com o client_id e o segredo que o canal deu." />
        ) : null}
        {page.data && page.data.length > 0 ? <ul className="space-y-3">{page.data.map((r) => <AppCard key={r.channel} row={r} refresh={refresh} />)}</ul> : null}
        <ReleaseSeller />
      </div>
      {back ? (
        <TestUserReturnDialog back={back} channelName={page.data?.find((r) => r.channel === back.channel)?.channelName ?? back.channel} onClose={() => setBack(null)} />
      ) : null}
    </>
  )
}
