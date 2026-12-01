import * as Dialog from '@radix-ui/react-dialog'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { confirmConectaRegistration, getGetConectaRegistrationQueryKey, registerConecta, revokeConectaRegistration, useGetConectaRegistration } from '@/api/generated/bemaqui'
import type { ConectaRegistrationRow } from '@/api/generated/model'
import { Field, FormError } from '@/components/form/form'
import { applyServerErrors, inputClass, useZodForm } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime } from '@/lib/format'
import { z } from '@/lib/zod'
import { PageHeading } from '@/shell/PageHeading'
import { isConfirmationExpired } from './conecta-rules'

const CODE = /^[A-HJ-KMNP-Za-hj-kmnp-z2-9]{4}-?[A-HJ-KMNP-Za-hj-kmnp-z2-9]{4}-?[A-HJ-KMNP-Za-hj-kmnp-z2-9]{4}$/

const schema = z.object({
  host: z.string().min(1, 'Escolha o endereço.'),
  code: z.string().trim().regex(CODE, 'Use o código de 12 letras e números gerado no Conecta (XXXX-XXXX-XXXX).'),
  totpCode: z.string().trim().regex(/^\d{6}$/, 'Informe os 6 números do app autenticador.'),
})

const TONE = { Active: 'ok', Pending: 'warn', Revoked: 'neutral' } as const

/** Formulário "Registrar no Conecta" / "Rotacionar" (INT-05 CA 14): endereço da lista, código do Conecta e 2FA de novo. */
function RegisterDialog({ hosts, host, rotate, onDone }: { hosts: string[]; host?: string; rotate?: boolean; onDone: () => Promise<void> }) {
  const [open, setOpen] = useState(false)
  const form = useZodForm(schema, { defaultValues: { host: host ?? (hosts.length === 1 ? hosts[0] : ''), code: '', totpCode: '' } })
  const { errors } = form.formState
  const verb = rotate ? 'Rotacionar' : 'Registrar no Conecta'
  const submit = form.handleSubmit(async (v) => {
    try {
      const row = await registerConecta({ host: v.host, code: v.code, totpCode: v.totpCode })
      setOpen(false)
      form.reset()
      notifySuccess(row.status === 'Pending' ? 'Registrado. Falta a confirmação do Conecta: use "Confirmar de novo".' : rotate ? 'Rotacionado' : 'Registrado')
      await onDone()
    } catch (e) {
      applyServerErrors(form, e)
    }
  })
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) form.reset() }}>
      <Dialog.Trigger className={rotate ? 'rounded-md border border-border px-3 py-2 text-sm font-semibold' : 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'}>{verb}</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-[8vh] z-50 max-h-[86vh] w-[min(520px,calc(100vw-32px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">{verb}</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">
            {rotate
              ? 'No Conecta, em Super Admin → Ambientes ERP, clique "Rotacionar" e cole aqui o código. A credencial nova vale assim que o Conecta confirmar.'
              : 'No Conecta, em Super Admin → Ambientes ERP, crie o ambiente com este endereço e cole aqui o código. O segredo fica só no Conecta; aqui guardamos uma impressão dele.'}
          </Dialog.Description>
          <form onSubmit={(e) => void submit(e)} noValidate className="mt-3 space-y-3">
            <FormError message={errors.root?.server?.message} />
            <Field label="Endereço da empresa" hint="O Conecta confere que este endereço abre este BemAqui Empresas." error={errors.host?.message}>
              {(p) => (
                <select {...p} {...form.register('host')} disabled={!!host} className={inputClass}>
                  {hosts.length !== 1 && !host ? <option value="">Escolha</option> : null}
                  {(host ? [host] : hosts).map((h) => <option key={h} value={h}>{h}</option>)}
                </select>
              )}
            </Field>
            <Field label="Código do Conecta" hint="Vale 10 minutos e uma vez só." error={errors.code?.message}>
              {(p) => <input {...p} {...form.register('code')} autoComplete="off" spellCheck={false} placeholder="XXXX-XXXX-XXXX" className={`${inputClass} font-mono uppercase`} />}
            </Field>
            <Field label="Código do 2FA" hint="Os 6 números do seu app autenticador." error={errors.totpCode?.message}>
              {(p) => <input {...p} {...form.register('totpCode')} inputMode="numeric" autoComplete="one-time-code" className={`${inputClass} tabular-nums`} />}
            </Field>
            <div className="flex justify-end gap-2 pt-2">
              <Dialog.Close className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</Dialog.Close>
              <button type="submit" disabled={form.formState.isSubmitting} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">
                {form.formState.isSubmitting ? 'Registrando…' : verb}
              </button>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function RegistrationCard({ row, hosts, refresh }: { row: ConectaRegistrationRow; hosts: string[]; refresh: () => Promise<void> }) {
  const [totp, setTotp] = useState('')
  const tone = TONE[row.status as keyof typeof TONE] ?? 'neutral'
  // Revisão B1: passou do prazo do Conecta sem confirmar. Na rotação, o pendente deixa de valer; em qualquer caso, rotacionar.
  const expired = isConfirmationExpired(row)
  return (
    <li className="rounded-md border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-2">
        <b className="font-semibold">{row.host}</b>
        <StatusChip tone={tone}>{row.statusLabel}</StatusChip>
      </div>
      <dl className="mt-2 grid gap-x-6 gap-y-1 text-sm text-muted-foreground sm:grid-cols-2">
        <div>Registrado em <span className="tabular-nums text-foreground">{formatDateTime(row.registeredAt)}</span></div>
        {row.rotatedAt ? <div>Rotacionado em <span className="tabular-nums text-foreground">{formatDateTime(row.rotatedAt)}</span></div> : null}
        {row.revokedAt ? <div>Revogado em <span className="tabular-nums text-foreground">{formatDateTime(row.revokedAt)}</span></div> : null}
        <div>Ambiente no Conecta <code className="text-xs text-foreground">{row.conectaEnvironmentId.slice(0, 8)}</code></div>
      </dl>
      {expired ? (
        <p role="alert" className="mt-2 rounded-md bg-crit-soft p-2 text-sm font-semibold text-crit-ink">
          Confirmação vencida: rotacione. Gere um código novo no Conecta ("Rotacionar") e use em "Rotacionar" aqui; a credencial nova não vale até lá.
        </p>
      ) : row.status === 'Pending' ? (
        <p role="note" className="mt-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
          O Conecta ainda não confirmou. Enquanto isso, as duas credenciais valem. Se ninguém confirmar até {row.confirmBefore ? formatDateTime(row.confirmBefore) : 'o fim do prazo'}, gere um código novo no Conecta.
        </p>
      ) : null}
      {row.status !== 'Revoked' ? (
        <div className="mt-3 flex flex-wrap gap-2">
          {expired ? <RegisterDialog hosts={hosts} host={row.host} rotate onDone={refresh} /> : null}
          {row.status === 'Pending' && !expired ? (
            <button type="button" onClick={async () => { await confirmConectaRegistration(row.id); notifySuccess('Confirmado'); await refresh() }} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">
              Confirmar de novo
            </button>
          ) : null}
          {row.status === 'Active' ? <RegisterDialog hosts={hosts} host={row.host} rotate onDone={refresh} /> : null}
          <ConfirmDialog
            verb="Revogar"
            done="Revogado"
            title={`Revogar o registro de ${row.host}?`}
            destructive
            description={
              <span className="block space-y-2">
                <span className="block">O Conecta deixa de renovar o acesso das empresas deste ambiente agora. Revogue também no Conecta para apagar a credencial de lá.</span>
                <input aria-label="Código do 2FA" value={totp} onChange={(e) => setTotp(e.target.value)} inputMode="numeric" autoComplete="one-time-code" placeholder="Código do 2FA (6 números)" className={`${inputClass} tabular-nums`} />
              </span>
            }
            onConfirm={async () => { await revokeConectaRegistration(row.id, { totpCode: totp }); setTotp(''); await refresh() }}
            trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold text-crit-ink">Revogar</button>}
          />
        </div>
      ) : null}
    </li>
  )
}

/** Plataforma → Conecta (INT-05 CA 13 a 19): registro deste ambiente do BemAqui Empresas no Conecta, sem segredo pelo terminal. */
export function PlatformConectaPage() {
  const client = useQueryClient()
  const page = useGetConectaRegistration()
  const [registered, setRegistered] = useState(false)
  const refresh = async () => { await client.invalidateQueries({ queryKey: getGetConectaRegistrationQueryKey() }) }

  if (page.isPending) return <Skeleton className="h-64" />
  if (page.isError) return <ErrorState title="Não foi possível carregar o registro no Conecta." onRetry={() => page.refetch()} />

  const { registrations, hosts, legacyConfigured } = page.data
  const active = registrations.filter((r) => r.status !== 'Revoked')
  const afterRegister = async () => { setRegistered(true); await refresh() }

  return (
    <>
      <PageHeading title="Conecta">
        <div className="mt-2 flex flex-wrap items-center justify-between gap-2">
          <p className="text-muted-foreground">Registro deste BemAqui Empresas no Conecta (BemAqui Atende). Sem ele, nenhuma empresa daqui consegue conectar.</p>
          {active.length > 0 ? <RegisterDialog hosts={hosts} onDone={afterRegister} /> : null}
        </div>
      </PageHeading>
      {registered ? (
        <div className="mb-4">
          <NextSteps onDismiss={() => setRegistered(false)} steps={[{ label: 'Agora cada empresa conecta em Configurações → Integrações → Conecta', onSelect: () => setRegistered(false) }]} />
        </div>
      ) : null}
      {legacyConfigured ? (
        <p role="note" className="mb-4 rounded-md border border-border bg-card p-3 text-sm">
          <StatusChip tone="info">Configuração antiga</StatusChip> A credencial da variável do servidor continua aceita junto com os registros abaixo. Depois que o registro estiver ativo e uma renovação passar, ela pode ser removida (runbook do Conecta, §1a).
        </p>
      ) : null}
      {registrations.length === 0 ? (
        <EmptyState
          title="Este ambiente ainda não está registrado no Conecta."
          description="Peça ao Super Admin do Conecta um código de registro para um dos endereços abaixo e cole aqui, com o seu 2FA."
          action={hosts.length > 0 ? <RegisterDialog hosts={hosts} onDone={afterRegister} /> : <span className="text-sm text-muted-foreground">Nenhuma empresa ativa neste ambiente: provisione um tenant primeiro.</span>}
        />
      ) : (
        <ul className="space-y-3">{registrations.map((r) => <RegistrationCard key={r.id} row={r} hosts={hosts} refresh={refresh} />)}</ul>
      )}
    </>
  )
}
