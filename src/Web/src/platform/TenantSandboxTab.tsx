import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { type FormEvent, useState } from 'react'
import { approveTenantSandboxInviteAddress, getGetTenantSandboxQueryKey, useGetTenantSandbox } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { TOTP_PATTERN, TotpInput } from './partner-apps/ActionDialog'
import { partnerAppStatus } from './partner-apps/partner-app-rules'
import { technicalContactMailto } from './sandbox-rules'

const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const SECONDARY = 'rounded-md border border-border px-3 py-1.5 text-sm font-semibold'
const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

async function copyAddress(host: string) {
  try {
    await navigator.clipboard.writeText(`https://${host}`)
    notifySuccess('Endereço copiado')
  } catch {
    notifyError('Não foi possível copiar. Selecione o endereço e copie.')
  }
}

/** "Aprovar endereço para convite" (INT-12a CA 14, M2): endereço que não é o do proprietário nem do domínio do contato técnico, com o 2FA de novo. */
function ApproveAddressForm({ tenantKey, onDone }: { tenantKey: string; onDone: () => void }) {
  const client = useQueryClient()
  const [email, setEmail] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!EMAIL_PATTERN.test(email.trim())) { setError('Informe um e-mail válido.'); return }
    if (!TOTP_PATTERN.test(code)) { setError('Informe os 6 números do autenticador.'); return }
    setBusy(true)
    setError(undefined)
    try {
      const view = await approveTenantSandboxInviteAddress(tenantKey, { email: email.trim(), totpCode: code })
      client.setQueryData(getGetTenantSandboxQueryKey(tenantKey), view)
      setEmail('')
      notifySuccess('Endereço aprovado')
      onDone()
    } catch (err) {
      setError(err instanceof ApiError ? (Object.values(err.fields)[0]?.[0] ?? err.message) : 'Não foi possível aprovar o endereço. Tente de novo.')
    } finally {
      setCode('')
      setBusy(false)
    }
  }

  return (
    <form onSubmit={(e) => void submit(e)} noValidate className="space-y-2">
      <FormError message={error} />
      <label className="block space-y-1 text-sm">
        <span className="font-medium">E-mail</span>
        <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} className={inputClass} />
      </label>
      <TotpInput value={code} onChange={setCode} />
      <div className="flex justify-end"><button type="submit" disabled={busy} className={PRIMARY}>{busy ? 'Aprovando…' : 'Aprovar endereço'}</button></div>
    </form>
  )
}

/**
 * Aba "Ambiente de teste" do tenant (INT-12a CA 7 e 14; Telas): criada em, proprietário, endereço com "Copiar endereço", o aplicativo
 * liberado com o próximo passo de avisar o contato técnico, e os endereços de convite aprovados. Só para empresa de teste.
 */
export function TenantSandboxTab({ tenantKey }: { tenantKey: string }) {
  const view = useGetTenantSandbox(tenantKey)
  const [approving, setApproving] = useState(false)

  if (view.isPending) return <div className="space-y-3" aria-busy="true"><Skeleton className="h-28" /><Skeleton className="h-40" /></div>
  if (view.isError) return <ErrorState title="Não foi possível carregar o ambiente de teste." onRetry={() => void view.refetch()} />

  const s = view.data
  const room = s.approvedAddresses.length < s.maxApprovedAddresses
  const status = s.app ? partnerAppStatus(s.app.status) : null

  return (
    <div className="space-y-4">
      <section aria-labelledby="sbx-dados" className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
        <h2 id="sbx-dados" className="text-[17px] font-semibold">Empresa de teste</h2>
        <div className="grid gap-3 sm:grid-cols-3">
          <p><span className="block text-xs text-muted-foreground">Criada em</span><span className="tabular-nums">{formatDateTime(s.createdAt)}</span></p>
          <p><span className="block text-xs text-muted-foreground">Proprietário</span>{s.ownerEmail || '—'}</p>
          <div>
            <span className="block text-xs text-muted-foreground">Endereço</span>
            <span className="flex flex-wrap items-center gap-2"><code className="text-xs">{s.host || '—'}</code>
              {s.host ? <button type="button" onClick={() => void copyAddress(s.host)} className={SECONDARY}>Copiar endereço</button> : null}</span>
          </div>
        </div>
        <p className="text-muted-foreground">Para recomeçar do zero, crie outra empresa de teste e suspenda esta.</p>
      </section>

      <section aria-labelledby="sbx-app" className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
        <h2 id="sbx-app" className="text-[17px] font-semibold">Aplicativo</h2>
        {!s.app ? (
          <EmptyState title="Nenhum aplicativo usa esta empresa de teste." description="Libere o aplicativo do parceiro para esta empresa na aba Empresas do aplicativo."
            action={<Link to="/plataforma/aplicativos-parceiros" className={PRIMARY}>Liberar um aplicativo</Link>} />
        ) : (
          <>
            <p className="flex flex-wrap items-center gap-2">
              <Link to="/plataforma/aplicativos-parceiros/$clientId" params={{ clientId: s.app.clientId }} className="font-semibold text-primary">{s.app.name}</Link>
              {status ? <StatusChip tone={status.tone}>{status.label}</StatusChip> : null}
              <span className="text-muted-foreground">Contato técnico: {s.app.technicalContactEmail}</span>
            </p>
            <div role="note" className="space-y-2 rounded-md bg-info-soft p-3 text-info-ink">
              <p>Envie ao contato técnico o endereço da empresa de teste e a credencial de teste.</p>
              <div className="flex flex-wrap gap-2">
                {s.host ? <button type="button" onClick={() => void copyAddress(s.host)} className={SECONDARY}>Copiar endereço</button> : null}
                <a href={technicalContactMailto(s.app.technicalContactEmail, s.app.name, s.host)} className={SECONDARY}>Escrever para o contato técnico</a>
              </div>
            </div>
          </>
        )}
      </section>

      <section aria-labelledby="sbx-convites" className="space-y-3 rounded-md border border-border bg-card p-4 text-sm">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 id="sbx-convites" className="text-[17px] font-semibold">Endereços aprovados para convite</h2>
          <span className="tabular-nums text-muted-foreground">{s.approvedAddresses.length} de {s.maxApprovedAddresses}</span>
        </div>
        <p className="text-muted-foreground">O convite sai sem aprovação só para o endereço do proprietário e para o domínio do contato técnico do aplicativo (nunca para webmail). Outro endereço precisa ser aprovado aqui.</p>
        {s.approvedAddresses.length === 0 ? <p className="text-muted-foreground">Nenhum endereço aprovado.</p> : (
          <ul className="divide-y divide-border rounded-md border border-border">
            {s.approvedAddresses.map((a) => (
              <li key={a.email} className="flex flex-wrap items-center justify-between gap-2 p-2"><span>{a.email}</span><span className="tabular-nums text-xs text-muted-foreground">aprovado em {formatDateTime(a.approvedAt)}</span></li>
            ))}
          </ul>
        )}
        {!room ? <p className="text-muted-foreground">Limite de {s.maxApprovedAddresses} endereços atingido.</p>
          : approving ? <ApproveAddressForm tenantKey={tenantKey} onDone={() => setApproving(false)} />
            : <button type="button" onClick={() => setApproving(true)} className={SECONDARY}>Aprovar endereço para convite</button>}
      </section>
    </div>
  )
}
