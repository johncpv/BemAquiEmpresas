import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { generatePartnerAppCredential, getGetPlatformPartnerAppQueryKey, getListPartnerAppCredentialsQueryKey, revokePartnerAppCredential,
  rotatePartnerAppCredential, useListPartnerAppCredentials } from '@/api/generated/bemaqui'
import type { PartnerAppDetail, PartnerAppSecretRow } from '@/api/generated/model'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { ActionDialog } from './ActionDialog'
import { canGenerate, canRotate, contactMailto, ENVIRONMENTS, secretState } from './partner-app-rules'

const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'
const REVOKE_LIMIT = 'Revogar o segredo impede novas autenticações com ele. Para cortar também os acessos já emitidos, suspenda o aplicativo.'

/** O segredo recém-gerado: só no estado deste diálogo, nunca no cache do TanStack Query (CA 12). */
export interface IssuedSecret {
  clientId: string
  environment: string
  secret: string
  previousValidUntil?: string | null
}

/**
 * "Guarde o segredo agora" (CA 12): client_id, segredo, Copiar e a caixa "Guardei o segredo", sem a qual o diálogo não fecha (nem por Esc nem por fora).
 * Ao fechar, o valor some. Depois, oferece escrever ao contato técnico, sem o segredo no e-mail.
 */
export function SecretOnceDialog({ issued, contact, onClose }: { issued: IssuedSecret; contact: { email: string; name: string }; onClose: () => void }) {
  const [kept, setKept] = useState(false)
  const [copied, setCopied] = useState(false)
  const copy = async () => {
    await navigator.clipboard?.writeText(issued.secret)
    setCopied(true)
  }
  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o && kept) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content role="alertdialog" onEscapeKeyDown={(e) => { if (!kept) e.preventDefault() }} onPointerDownOutside={(e) => e.preventDefault()}
          className="fixed left-1/2 top-[10vh] z-50 w-[min(560px,calc(100vw-32px))] -translate-x-1/2 space-y-3 rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">Guarde o segredo agora</Dialog.Title>
          <Dialog.Description className="text-sm text-muted-foreground">Ele não aparece de novo. Se perder, troque o segredo.</Dialog.Description>
          <dl className="space-y-2 text-sm">
            <div><dt className="text-xs text-muted-foreground">Identificador</dt><dd><code className="text-xs">{issued.clientId}</code></dd></div>
            <div>
              <dt className="text-xs text-muted-foreground">Segredo</dt>
              <dd className="flex items-center gap-2">
                <code data-testid="partner-secret" className="min-w-0 flex-1 break-all rounded-sm bg-muted px-2 py-1 text-xs">{issued.secret}</code>
                <button type="button" onClick={() => void copy()} className={SECONDARY}>{copied ? 'Copiado' : 'Copiar'}</button>
              </dd>
            </div>
          </dl>
          {issued.previousValidUntil ? <p className="text-sm">O segredo anterior vale até <span className="tabular-nums">{formatDateTime(issued.previousValidUntil)}</span>.</p> : null}
          <p className="text-sm text-muted-foreground">Entregue o segredo ao parceiro por um canal combinado, fora do sistema.</p>
          <label className="flex items-center gap-2 text-sm font-medium">
            <input type="checkbox" checked={kept} onChange={(e) => setKept(e.target.checked)} />
            Guardei o segredo
          </label>
          <div className="flex flex-wrap justify-end gap-2">
            <a href={contactMailto(contact.email, contact.name)} className={SECONDARY}>Escrever para o contato técnico</a>
            <button type="button" disabled={!kept} onClick={onClose} className={PRIMARY}>Fechar</button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function SecretRow({ row, app, onRevoked }: { row: PartnerAppSecretRow; app: PartnerAppDetail; onRevoked: () => Promise<void> }) {
  const state = secretState(row, formatDateTime)
  const live = row.state === 'Active' || row.state === 'Overlap'
  const [suspendAlso, setSuspendAlso] = useState(false)
  return (
    <li className="flex flex-wrap items-center gap-x-4 gap-y-1 border-t border-border py-2 text-sm first:border-t-0">
      <code className="text-xs">…{row.label}</code>
      <StatusChip tone={state.tone}>{state.label}</StatusChip>
      <span className="text-muted-foreground">criado em <span className="tabular-nums text-foreground">{formatDateTime(row.createdAt)}</span>{row.createdBy ? ` por ${row.createdBy}` : ''}</span>
      {live ? (
        <span className="ml-auto">
          <ActionDialog verb="Revogar" done="Segredo revogado" title="Revogar este segredo agora?" destructive totp reason="reason"
            description={REVOKE_LIMIT}
            extra={app.status === 'Homologated' ? (
              <label className="flex items-center gap-2 text-sm">
                <input type="checkbox" checked={suspendAlso} onChange={(e) => setSuspendAlso(e.target.checked)} />
                Suspender também (para vazamento)
              </label>
            ) : null}
            onConfirm={async ({ totpCode, reason }) => {
              await revokePartnerAppCredential(app.clientId, row.id, { totpCode, reason })
              await onRevoked()
              if (suspendAlso) notifySuccess('Segredo revogado. Agora suspenda o aplicativo no cartão Situação, com um código novo.')
            }}
            trigger={<button type="button" className="text-sm font-semibold text-crit-ink">Revogar <Dica nome="Revogar" texto={REVOKE_LIMIT} /></button>} />
        </span>
      ) : null}
    </li>
  )
}

/** Aba Credenciais (CA 12 a 15): um cartão por ambiente, com os segredos e as ações permitidas pela situação. */
export function CredentialsTab({ app }: { app: PartnerAppDetail }) {
  const client = useQueryClient()
  const list = useListPartnerAppCredentials(app.clientId)
  const [issued, setIssued] = useState<IssuedSecret | null>(null)
  const refresh = async () => {
    await Promise.all([
      client.invalidateQueries({ queryKey: getListPartnerAppCredentialsQueryKey(app.clientId) }),
      client.invalidateQueries({ queryKey: getGetPlatformPartnerAppQueryKey(app.clientId) }),
    ])
  }
  // O segredo vai direto para o estado do diálogo: chamada à função gerada, sem useMutation (nada no MutationCache).
  const issue = async (kind: 'generate' | 'rotate', environment: string, totpCode: string | null) => {
    const call = kind === 'generate' ? generatePartnerAppCredential : rotatePartnerAppCredential
    const r = await call(app.clientId, environment, { totpCode })
    setIssued({ clientId: r.clientId, environment: r.environment, secret: r.secret, previousValidUntil: r.previousValidUntil })
    await refresh()
  }

  if (list.isPending) return <Skeleton className="h-48" />
  if (list.isError) return <ErrorState title="Não foi possível carregar as credenciais." onRetry={() => list.refetch()} />

  return (
    <div className="space-y-4">
      <p className="rounded-md bg-info-soft p-3 text-sm text-info-ink">A credencial de teste passa a valer quando o ambiente de teste estiver disponível.</p>
      {ENVIRONMENTS.map((env) => {
        const rows = list.data.filter((r) => r.environment === env.server)
        const live = rows.filter((r) => r.state === 'Active' || r.state === 'Overlap')
        const overlap = live.find((r) => r.state === 'Overlap')
        const generate = canGenerate(app.status, env.key)
        return (
          <section key={env.key} aria-labelledby={`env-${env.key}`} className="space-y-2 rounded-md border border-border bg-card p-4">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h2 id={`env-${env.key}`} className="text-[17px] font-semibold">{env.key === 'test' ? 'Teste' : 'Produção'}</h2>
              <div className="flex flex-wrap gap-2">
                {live.length === 0 && generate ? (
                  <ActionDialog verb={`Gerar credencial de ${env.label}`} done="Credencial gerada" title={`Gerar credencial de ${env.label}?`} totp
                    description="O segredo aparece uma vez, logo depois de confirmar."
                    onConfirm={({ totpCode }) => issue('generate', env.key, totpCode)}
                    trigger={<button type="button" className={PRIMARY}>Gerar credencial de {env.label}</button>} />
                ) : null}
                {live.length > 0 && canRotate(app.status) ? (
                  <ActionDialog verb="Trocar segredo" done="Segredo trocado" title={`Trocar o segredo de ${env.label}?`} totp
                    description={overlap ? 'O segredo anterior ao atual para de valer agora.' : 'O anterior continua valendo por 24 horas, para o parceiro trocar sem parar.'}
                    onConfirm={({ totpCode }) => issue('rotate', env.key, totpCode)}
                    trigger={<button type="button" className={SECONDARY}>Trocar segredo <Dica nome="Trocar segredo" texto="O anterior continua valendo por 24 horas, para o parceiro trocar sem parar." /></button>} />
                ) : null}
              </div>
            </div>
            {overlap?.expiresAt ? <p className="text-sm text-warn-ink">O segredo anterior vale até <span className="tabular-nums">{formatDateTime(overlap.expiresAt)}</span>.</p> : null}
            {rows.length === 0 ? (
              <EmptyState title="Nenhuma credencial ainda."
                description={generate ? undefined : env.key === 'production' ? 'Credencial de produção só depois de homologado.' : 'Credencial de teste só depois de liberar para teste.'} />
            ) : (
              <ul>{rows.map((r) => <SecretRow key={r.id} row={r} app={app} onRevoked={refresh} />)}</ul>
            )}
          </section>
        )
      })}
      {issued ? <SecretOnceDialog issued={issued} contact={{ email: app.technicalContactEmail, name: app.name }} onClose={() => setIssued(null)} /> : null}
    </div>
  )
}

