import { useQueryClient } from '@tanstack/react-query'
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router'
import { useEffect, useRef, useState } from 'react'
import { discardPartnerApp, getGetPartnerAppChecklistQueryKey, getGetPartnerAppHistoryQueryKey, getGetPlatformPartnerAppQueryKey, getListPartnerAppsQueryKey, movePartnerApp, removePartnerAppLogo,
  updatePartnerApp, uploadPartnerAppLogo, useGetPartnerAppChecklist, useGetPartnerAppHistory, useGetPartnerAppOptions, useGetPlatformPartnerApp } from '@/api/generated/bemaqui'
import type { PartnerAppDetail, PartnerAppInput } from '@/api/generated/model'
import { ApiError, apiBlobUrl } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { initialsOf } from '@/pages/settings/integrations/partner-app'
import { PageHeading } from '@/shell/PageHeading'
import { ActionDialog, type ActionInput, TOTP_PATTERN, TotpInput } from './ActionDialog'
import { CredentialsTab } from './CredentialsTab'
import { HomologationTab } from './HomologationTab'
import { PartnerAppForm } from './PartnerAppForm'
import { blockedReason, contactMailto, MOVES, type Move, partnerAppStatus } from './partner-app-rules'
import { ReleasesTab } from './ReleasesTab'

const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'
const LIST = '/plataforma/aplicativos-parceiros'
const SUSPEND_TEXT = 'Ele para de autenticar em todas as empresas em segundos (até 2 minutos se o catálogo estiver instável). Os avisos ficam guardados até a volta. Nada é apagado.'

/** Pré-visualização do logo pela rota da plataforma (CA 8), via apiBlobUrl. */
function LogoPreview({ app, size = 'size-12' }: { app: PartnerAppDetail; size?: string }) {
  const [loaded, setUrl] = useState<string>()
  const url = app.hasLogo ? loaded : undefined
  useEffect(() => {
    if (!app.hasLogo) return
    let alive = true
    let made: string | undefined
    apiBlobUrl(`/api/v1/platform/partner-apps/${encodeURIComponent(app.clientId)}/logo`)
      .then((u) => { made = u; if (alive) setUrl(u); else URL.revokeObjectURL(u) })
      .catch(() => { if (alive) setUrl(undefined) })
    return () => { alive = false; if (made) URL.revokeObjectURL(made) }
  }, [app.clientId, app.hasLogo, app.version])
  return url
    ? <img src={url} alt="" className={`${size} shrink-0 rounded-sm object-contain`} />
    : <span aria-hidden="true" className={`grid ${size} shrink-0 place-items-center rounded-sm bg-muted text-sm font-bold`}>{initialsOf(app.name)}</span>
}

/** Cartão Situação (CA 10): situação, desde quando, quem, o motivo, um próximo passo e o que falta quando ele está bloqueado. */
function StatusCard({ app, onChanged, goTab }: { app: PartnerAppDetail; onChanged: () => Promise<void>; goTab: (tab: string) => void }) {
  const status = partnerAppStatus(app.status)
  const moves = MOVES[app.status] ?? []
  // INT-17 CA 4: Em homologação, promover só com o checklist cumprido; o motivo vem do servidor.
  const checklist = useGetPartnerAppChecklist(app.clientId, { query: { enabled: app.status === 'Certifying' } })
  const blocked = app.status === 'Certifying'
    ? (checklist.isPending ? 'Conferindo o checklist de homologação…' : checklist.isError ? 'Não foi possível conferir o checklist de homologação.' : checklist.data.promoteBlockedReason ?? null)
    : blockedReason(app)
  const move = async (m: Move, input: ActionInput) => {
    const r = await movePartnerApp(app.clientId, { to: m.to, reason: input.reason, totpCode: input.totpCode, version: app.version })
    await onChanged()
    if (r.applied === false) notifySuccess(m.to === 'Suspended' ? 'Suspensão gravada. A parada completa pode levar até 2 minutos.' : 'Reativação gravada. A volta completa pode levar até 2 minutos.')
  }
  return (
    <section aria-labelledby="situacao" className={`space-y-3 rounded-md border border-border bg-card p-4 ${app.status === 'Suspended' ? 'border-l-4 border-l-crit' : ''}`}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="situacao" className="text-[17px] font-semibold">Situação</h2>
        <StatusChip tone={status.tone}>{status.label}</StatusChip>
      </div>
      <p className="text-sm text-muted-foreground">
        {app.statusChangedAt ? <>Desde <span className="tabular-nums text-foreground">{formatDateTime(app.statusChangedAt)}</span>{app.statusChangedBy ? ` · por ${app.statusChangedBy}` : ''}</> : <>Criado em <span className="tabular-nums text-foreground">{formatDateTime(app.createdAt)}</span></>}
      </p>
      {app.statusReason ? <p className="text-sm"><span className="text-muted-foreground">Motivo: </span>{app.statusReason}</p> : null}
      {blocked ? (
        <p role="note" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
          {blocked}{' '}
          {app.status === 'Testing' ? <button type="button" onClick={() => goTab('credenciais')} className="font-semibold underline">Abrir Credenciais</button> : null}
          {app.status === 'Certifying' ? <button type="button" onClick={() => goTab('homologacao')} className="font-semibold underline">Abrir Homologação</button> : null}
        </p>
      ) : null}
      {app.status === 'Homologated' && !app.hasLiveProductionSecret ? (
        <p role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
          Falta a credencial de produção. <button type="button" onClick={() => goTab('credenciais')} className={SECONDARY}>Gerar credencial de produção</button>
        </p>
      ) : app.status === 'Homologated' && app.releasedTenants === 0 ? (
        <p role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md bg-info-soft p-2 text-sm text-info-ink">
          Nenhuma empresa enxerga este aplicativo. <button type="button" onClick={() => goTab('empresas')} className={SECONDARY}>Liberar para empresa</button>
        </p>
      ) : null}
      <div className="flex flex-wrap gap-2">
        {moves.map((m, i) => (
          <ActionDialog key={m.to} verb={m.verb} done={m.done} title={m.title(app.name)} totp={m.totp} reason={m.reason} destructive={m.to === 'Suspended'}
            description={m.to === 'Suspended' ? SUSPEND_TEXT : undefined}
            onConfirm={(input) => move(m, input)}
            trigger={<button type="button" disabled={i === 0 && !!blocked} className={i === 0 ? `${PRIMARY} disabled:opacity-60` : SECONDARY}>{m.verb}</button>} />
        ))}
        <a href={contactMailto(app.technicalContactEmail, app.name)} className={SECONDARY}>Escrever para o contato técnico</a>
      </div>
    </section>
  )
}

/** Logo (CA 8): PNG ou JPEG de até 1 MB e 1024 × 1024 px; o servidor confere pelos bytes. Pede 2FA quando o aplicativo já saiu de Rascunho. */
function LogoCard({ app, onChanged }: { app: PartnerAppDetail; onChanged: () => Promise<void> }) {
  const input = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [code, setCode] = useState('')
  const [busy, setBusy] = useState(false)
  const needsCode = app.everPromoted
  const send = async () => {
    if (!file) return
    setBusy(true)
    try {
      await uploadPartnerAppLogo(app.clientId, { file, totpCode: needsCode ? code : undefined })
      setFile(null)
      if (input.current) input.current.value = ''
      notifySuccess('Logo enviado')
      await onChanged()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível enviar o logo.')
    } finally {
      setCode('')
      setBusy(false)
    }
  }
  return (
    <section aria-labelledby="logo" className="space-y-3 rounded-md border border-border bg-card p-4">
      <h2 id="logo" className="text-[17px] font-semibold">Logo</h2>
      <div className="flex flex-wrap items-center gap-3">
        <LogoPreview app={app} size="size-16" />
        <div className="space-y-2 text-sm">
          <input ref={input} type="file" accept="image/png,image/jpeg" aria-label="Arquivo do logo" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
          <p className="text-muted-foreground">PNG ou JPEG de até 1 MB e 1024 × 1024 px.</p>
        </div>
      </div>
      {file ? (
        <div className="flex flex-wrap items-end gap-2">
          {needsCode ? <div className="w-48"><TotpInput value={code} onChange={setCode} /></div> : null}
          <button type="button" disabled={busy || (needsCode && !TOTP_PATTERN.test(code))} onClick={() => void send()} className={`${PRIMARY} disabled:opacity-60`}>{busy ? 'Enviando…' : 'Enviar logo'}</button>
        </div>
      ) : null}
      {app.hasLogo ? (
        <ActionDialog verb="Remover logo" done="Logo removido" title={`Remover o logo do ${app.name}?`} totp={needsCode}
          description="As empresas passam a ver as iniciais do aplicativo."
          onConfirm={async ({ totpCode }) => { await removePartnerAppLogo(app.clientId, { totpCode }); await onChanged() }}
          trigger={<button type="button" className="text-sm font-semibold text-crit-ink">Remover logo</button>} />
      ) : null}
    </section>
  )
}

/** Histórico (CA 24): recolhido, da mais nova para a mais antiga, paginado no servidor. */
function History({ app }: { app: PartnerAppDetail }) {
  const [open, setOpen] = useState(false)
  const [page, setPage] = useState(1)
  const history = useGetPartnerAppHistory(app.clientId, { page, pageSize: 20 }, { query: { enabled: open } })
  return (
    <details onToggle={(e) => setOpen((e.target as HTMLDetailsElement).open)} className="rounded-md border border-border bg-card p-4">
      <summary className="cursor-pointer text-[17px] font-semibold">Histórico</summary>
      <div className="mt-3">
        {!open ? null : history.isPending ? <Skeleton className="h-24" /> : history.isError ? (
          <ErrorState title="Não foi possível carregar o histórico." onRetry={() => history.refetch()} />
        ) : history.data.items.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma ação registrada.</p> : (
          <>
            <ol className="space-y-2 text-sm">
              {history.data.items.map((h, i) => (
                <li key={`${h.at}-${i}`} className="border-t border-border pt-2 first:border-t-0 first:pt-0">
                  <span className="tabular-nums text-muted-foreground">{formatDateTime(h.at)}</span>{h.by ? <span className="text-muted-foreground"> · {h.by}</span> : null}
                  <span className="block">{h.summary}</span>
                </li>
              ))}
            </ol>
            <div className="mt-3 flex gap-2">
              <button type="button" disabled={page <= 1} onClick={() => setPage((p) => p - 1)} className={`${SECONDARY} disabled:opacity-60`}>Anterior</button>
              <button type="button" disabled={page * 20 >= history.data.total} onClick={() => setPage((p) => p + 1)} className={`${SECONDARY} disabled:opacity-60`}>Próxima</button>
            </div>
          </>
        )}
      </div>
    </details>
  )
}

/** Cadastro (CA 5 a 9): formulário; depois de qualquer mudança de situação, salvar pede o código (CA 7). Rascunho nunca promovido pode ser descartado. */
function RegistrationTab({ app, onChanged, goTab }: { app: PartnerAppDetail; onChanged: () => Promise<void>; goTab: (tab: string) => void }) {
  const options = useGetPartnerAppOptions()
  const navigate = useNavigate()
  const client = useQueryClient()
  const [pending, setPending] = useState<{ input: PartnerAppInput; resolve: () => void; reject: (e: unknown) => void } | null>(null)
  const save = async (input: PartnerAppInput) => {
    await updatePartnerApp(app.clientId, { app: input, version: app.version, totpCode: null })
    notifySuccess('Cadastro salvo')
    await onChanged()
  }
  return (
    <div className="space-y-4">
      <StatusCard app={app} onChanged={onChanged} goTab={goTab} />
      <section aria-labelledby="cadastro" className="space-y-3 rounded-md border border-border bg-card p-4">
        <h2 id="cadastro" className="text-[17px] font-semibold">Cadastro</h2>
        {options.isPending ? <Skeleton className="h-64" /> : options.isError ? <ErrorState title="Não foi possível carregar os escopos." onRetry={() => options.refetch()} /> : (
          <PartnerAppForm key={app.version} options={options.data} app={app} submitLabel="Salvar cadastro" busyLabel="Salvando…" effects={app.everPromoted}
            onSubmit={(input) => (app.everPromoted
              ? new Promise<void>((resolve, reject) => setPending({ input, resolve, reject }))
              : save(input))} />
        )}
      </section>
      {pending ? (
        <ActionDialog open verb="Salvar cadastro" done="Cadastro salvo" title="Confirme o código para salvar" totp
          onOpenChange={(o) => { if (!o) { pending.resolve(); setPending(null) } }}
          onConfirm={async ({ totpCode }) => {
            try {
              await updatePartnerApp(app.clientId, { app: pending.input, version: app.version, totpCode })
            } catch (e) {
              // Erro de campo (422) volta para o formulário; código errado fica no diálogo.
              if (e instanceof ApiError && Object.keys(e.fields).length > 0) { pending.reject(e); setPending(null); return }
              throw e
            }
            pending.resolve()
            setPending(null)
            await onChanged()
          }} />
      ) : null}
      <LogoCard app={app} onChanged={onChanged} />
      <History app={app} />
      {app.status === 'Draft' && !app.everPromoted ? (
        <ActionDialog verb="Descartar rascunho" done="Rascunho descartado" title={`Descartar o rascunho de ${app.name}?`} destructive totp={false}
          description="O cadastro é apagado. A auditoria guarda o registro."
          onConfirm={async () => {
            await discardPartnerApp(app.clientId)
            await client.invalidateQueries({ queryKey: getListPartnerAppsQueryKey() })
            void navigate({ to: LIST })
          }}
          trigger={<button type="button" className="text-sm font-semibold text-crit-ink">Descartar rascunho</button>} />
      ) : null}
    </div>
  )
}

const TABS = [['cadastro', 'Cadastro'], ['homologacao', 'Homologação'], ['credenciais', 'Credenciais'], ['empresas', 'Empresas']] as const

/** Detalhe do aplicativo parceiro (INT-11, Telas): cabeçalho com logo, nome, identificador (Copiar) e situação; abas Cadastro, Homologação (INT-17), Credenciais e Empresas. */
export function PartnerAppDetailPage() {
  const { clientId } = useParams({ strict: false }) as { clientId: string }
  const { aba } = useSearch({ strict: false }) as { aba?: string }
  const navigate = useNavigate()
  const client = useQueryClient()
  const detail = useGetPlatformPartnerApp(clientId, { query: { retry: (n, e) => !(e instanceof ApiError && e.status === 404) && n < 2 } })
  const tab = (t: string) => void navigate({ to: '.', search: { aba: t }, replace: true } as never)
  const refresh = async () => {
    await Promise.all([
      client.invalidateQueries({ queryKey: getGetPlatformPartnerAppQueryKey(clientId) }),
      client.invalidateQueries({ queryKey: getGetPartnerAppHistoryQueryKey(clientId) }),
      client.invalidateQueries({ queryKey: getGetPartnerAppChecklistQueryKey(clientId) }),
      client.invalidateQueries({ queryKey: getListPartnerAppsQueryKey() }),
    ])
  }

  if (detail.isPending) return <div className="space-y-4"><Skeleton className="h-16" /><Skeleton className="h-40" /><Skeleton className="h-64" /></div>
  if (detail.isError) {
    return detail.error instanceof ApiError && detail.error.status === 404
      ? <EmptyState title="Aplicativo não encontrado." action={<Link to={LIST} className={PRIMARY}>Ver aplicativos</Link>} />
      : <ErrorState title="Não foi possível carregar o aplicativo." onRetry={() => detail.refetch()} />
  }

  const app = detail.data
  const status = partnerAppStatus(app.status)
  const current = TABS.some(([id]) => id === aba) ? aba : 'cadastro'
  return (
    <>
      <PageHeading title={app.name}>
        <div className="mt-1 flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
          <LogoPreview app={app} size="size-8" />
          <code className="text-xs text-foreground">{app.clientId}</code>
          <button type="button" onClick={() => void navigator.clipboard?.writeText(app.clientId).then(() => notifySuccess('Identificador copiado'))} className="text-xs font-semibold text-primary">Copiar</button>
          <StatusChip tone={status.tone}>{status.label}</StatusChip>
        </div>
      </PageHeading>
      <nav aria-label="Seções do aplicativo" className="mb-4 flex gap-1 border-b border-border">
        {TABS.map(([id, text]) => (
          <button key={id} type="button" onClick={() => tab(id)} aria-current={current === id ? 'page' : undefined} className="border-b-2 border-transparent px-3 pb-2 text-sm font-medium text-muted-foreground aria-[current=page]:border-signal aria-[current=page]:text-foreground">
            {text}
          </button>
        ))}
      </nav>
      {current === 'credenciais' ? <CredentialsTab app={app} /> : current === 'empresas' ? <ReleasesTab app={app} />
        : current === 'homologacao' ? <HomologationTab app={app} onChanged={refresh} goTab={tab} /> : <RegistrationTab app={app} onChanged={refresh} goTab={tab} />}
    </>
  )
}
