import * as Dialog from '@radix-ui/react-dialog'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { provisionTenant, useListBusinessProfiles, useListPlanModules, useListPlans } from '@/api/generated/bemaqui'
import { Field, FormError } from '@/components/form/form'
import { applyServerErrors, inputClass, useZodForm } from '@/components/form/form-utils'
import { StageIndicator } from '@/components/ui/stage-indicator'
import { Dica } from '@/help/Dica'
import { isValidCnpj } from '@/lib/masks'
import { z } from '@/lib/zod'
import { ProfileCards, SegmentPicker } from './ProfileStep'
import { profileChoices, profilesWithSegments, toggleProfile, uncoveredModules, type SegmentChoice } from './profile-rules'
import { SANDBOX_KEY_PREFIX, SANDBOX_KEY_REST, SANDBOX_KEY_REST_MESSAGE, sandboxHostPreview, sandboxKey } from './sandbox-rules'

const KEY_PATTERN = /^[a-z][a-z0-9-]{1,29}[a-z0-9]$/
const HOST_PATTERN = /^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]*$/

// Empresa de teste (INT-12a CA 4 e 5): chave com o prefixo fixo, sem CNPJ, plano, perfil nem endereço (o servidor monta) e com o 2FA de novo.
const schema = z.object({
  sandbox: z.boolean(),
  key: z.string(),
  legalName: z.string().min(2, 'Informe a razão social.'),
  tradeName: z.string().optional(),
  document: z.string().optional(),
  host: z.string(),
  ownerEmail: z.email('Informe um e-mail válido.'),
  plan: z.string().optional(),
  totpCode: z.string(),
}).superRefine((v, ctx) => {
  const issue = (path: string, message: string) => ctx.addIssue({ code: 'custom', path: [path], message })
  if (v.sandbox) {
    if (!SANDBOX_KEY_REST.test(v.key)) issue('key', SANDBOX_KEY_REST_MESSAGE)
    if (!/^\d{6}$/.test(v.totpCode)) issue('totpCode', 'Informe os 6 números do autenticador.')
    return
  }
  if (!KEY_PATTERN.test(v.key)) issue('key', 'Use de 3 a 31 letras minúsculas, números ou hífen, começando por letra.')
  else if (v.key.startsWith(SANDBOX_KEY_PREFIX)) issue('key', `A chave ${SANDBOX_KEY_PREFIX}… é reservada à empresa de teste.`)
  if (v.document && !isValidCnpj(v.document)) issue('document', 'CNPJ inválido. Confira os dígitos.')
  if (!HOST_PATTERN.test(v.host)) issue('host', 'Informe um endereço válido, como empresa.bemaquiapp.com.br.')
})

type Step = 'dados' | 'perfil' | 'segmento' | 'plano'
const STEP_NAMES: Record<Step, string> = { dados: 'Empresa', perfil: 'Perfil de negócio', segmento: 'Segmento', plano: 'Plano' }
// Plano usado quando o super admin deixa "Padrão" (EfProvisioningCatalog.DefaultPlan).
const DEFAULT_PLAN = 'Piloto'
const SANDBOX_TIP = 'Para o desenvolvedor de um parceiro testar a integração. Nada sai para banco, prefeitura nem cliente. Não vira empresa real depois.'
const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'

/**
 * "Provisionar tenant" (FND-03b CA 2 e 3; PERF-02 CA 1 a 3): dados da empresa, perfil de negócio (um ou mais), segmento dos perfis que
 * têm, e o plano, com o aviso do que o plano não cobre. Roda em segundo plano e abre o progresso. Sem mexer, o perfil é Fábrica.
 * Com "Empresa de teste" (INT-12a CA 4): um passo só, confirmação "Empresa de teste criada" e o próximo passo de liberar um aplicativo.
 */
export function ProvisionDialog() {
  const [open, setOpen] = useState(false)
  const [step, setStep] = useState<Step>('dados')
  const [selected, setSelected] = useState<string[]>(['factory'])
  const [segments, setSegments] = useState<SegmentChoice>({ factory: null })
  const [profileError, setProfileError] = useState<string>()
  const [createdSandbox, setCreatedSandbox] = useState<string | null>(null)
  const navigate = useNavigate()
  const plans = useListPlans({ query: { enabled: open } })
  const planModules = useListPlanModules({ query: { enabled: open } })
  const catalog = useListBusinessProfiles({ query: { enabled: open, staleTime: Infinity } })
  const form = useZodForm(schema, { defaultValues: { sandbox: false, key: '', legalName: '', tradeName: '', document: '', host: '', ownerEmail: '', plan: '', totpCode: '' } })
  const { errors } = form.formState
  const sandbox = form.watch('sandbox')
  const profiles = catalog.data ?? []
  const withSegments = profilesWithSegments(profiles, selected)
  const steps: Step[] = sandbox ? ['dados'] : withSegments.length > 0 ? ['dados', 'perfil', 'segmento', 'plano'] : ['dados', 'perfil', 'plano']
  const index = steps.indexOf(step)
  const last = index === steps.length - 1

  const reset = () => { form.reset(); setStep('dados'); setSelected(['factory']); setSegments({ factory: null }); setProfileError(undefined); setCreatedSandbox(null) }
  const chosenPlan = () => form.getValues('plan') || (plans.data?.length === 1 ? plans.data[0] : null)

  const submit = form.handleSubmit(async (v) => {
    try {
      const accepted = v.sandbox
        ? await provisionTenant({ key: sandboxKey(v.key), legalName: v.legalName, tradeName: null, document: null, host: null, ownerEmail: v.ownerEmail, plan: null, profiles: null, sandbox: true, totpCode: v.totpCode })
        : await provisionTenant({
          key: v.key, legalName: v.legalName, tradeName: v.tradeName || null, document: v.document || null, host: v.host, ownerEmail: v.ownerEmail, plan: chosenPlan(),
          profiles: profileChoices(selected, segments),
        })
      if (v.sandbox) {
        // CA 7 (propositivo): a confirmação fica no diálogo, com o próximo passo de liberar um aplicativo.
        setCreatedSandbox(accepted.key)
        return
      }
      setOpen(false)
      reset()
      await navigate({ to: '/plataforma/tenants/$key', params: { key: accepted.key } })
    } catch (e) {
      applyServerErrors(form, e)
      if (v.sandbox) form.setValue('totpCode', '')
      // Erro de campo dos dados da empresa: volta para o passo onde ele está.
      if (Object.keys(form.formState.errors).some((k) => k !== 'root' && k !== 'plan')) setStep('dados')
    }
  })

  const next = async () => {
    if (step === 'dados' && !(await form.trigger(['key', 'legalName', 'tradeName', 'document', 'host', 'ownerEmail']))) return
    if (step === 'perfil' && selected.length === 0) { setProfileError('Escolha ao menos um perfil.'); return }
    setStep(steps[index + 1])
  }

  const text = (name: 'key' | 'legalName' | 'tradeName' | 'document' | 'host' | 'ownerEmail', label: string, hint?: string, type = 'text') => (
    <Field label={label} hint={hint} error={errors[name]?.message}>{(p) => <input {...p} type={type} {...form.register(name)} className={inputClass} />}</Field>
  )

  const planName = form.watch('plan') || (plans.data?.length === 1 ? plans.data[0] : DEFAULT_PLAN)
  const uncovered = uncoveredModules(profiles, selected, planModules.data?.find((p) => p.name === planName)?.modules)
  const leave = async (to: 'apps' | 'tenant') => {
    const key = createdSandbox
    setOpen(false)
    reset()
    if (to === 'apps') await navigate({ to: '/plataforma/aplicativos-parceiros' })
    else if (key) await navigate({ to: '/plataforma/tenants/$key', params: { key }, search: { aba: 'teste' } as never })
  }

  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) reset() }}>
      <Dialog.Trigger className={PRIMARY}>Provisionar tenant</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-[5vh] z-50 max-h-[90vh] w-[min(560px,calc(100vw-32px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          {createdSandbox ? (
            <>
              <Dialog.Title className="text-base font-semibold">Empresa de teste criada</Dialog.Title>
              <Dialog.Description className="mt-1 text-sm text-muted-foreground">
                A empresa <b className="font-semibold text-foreground">{createdSandbox}</b> está sendo preparada com os dados de exemplo. O proprietário recebe o convite ao concluir.
              </Dialog.Description>
              <div className="mt-4 flex flex-wrap justify-end gap-2">
                <button type="button" onClick={() => void leave('tenant')} className={SECONDARY}>Abrir a empresa de teste</button>
                <button type="button" onClick={() => void leave('apps')} className={PRIMARY}>Liberar um aplicativo para esta empresa</button>
              </div>
            </>
          ) : (
            <>
              <Dialog.Title className="text-base font-semibold">Provisionar tenant</Dialog.Title>
              <Dialog.Description className="mt-1 text-sm text-muted-foreground">Cria o banco, aplica a estrutura e o perfil de negócio, carrega os dados iniciais e convida o proprietário.</Dialog.Description>
              {steps.length > 1 ? <div className="mt-3"><StageIndicator stages={steps.map((s) => STEP_NAMES[s])} current={index} /></div> : null}
              <form onSubmit={(e) => { if (!last) { e.preventDefault(); void next() } else void submit(e) }} noValidate className="mt-3 space-y-3">
                <FormError message={errors.root?.server?.message} />
                {step === 'dados' ? (
                  <>
                    <div className="flex items-center gap-1">
                      <label className="flex min-h-11 items-center gap-2 text-sm font-medium">
                        <input type="checkbox" {...form.register('sandbox')} className="size-4" />
                        Empresa de teste
                      </label>
                      <Dica nome="Empresa de teste" texto={SANDBOX_TIP} />
                    </div>
                    {sandbox ? (
                      <>
                        <Field label="Chave" hint={`Identifica a empresa de teste. O começo ${SANDBOX_KEY_PREFIX} é fixo.`} error={errors.key?.message}>
                          {(p) => (
                            <div className="flex items-stretch">
                              <span aria-hidden="true" className="inline-flex items-center rounded-l-md border border-r-0 border-input bg-muted px-3 text-sm text-muted-foreground">{SANDBOX_KEY_PREFIX}</span>
                              <input {...p} {...form.register('key')} className={`${inputClass} rounded-l-none`} />
                            </div>
                          )}
                        </Field>
                        {text('legalName', 'Nome', 'A razão social fica "Empresa de teste — nome".')}
                        <Field label="Endereço" hint="Montado pelo sistema a partir da chave. Não muda.">
                          {(p) => <input {...p} readOnly value={sandboxHostPreview(form.watch('key'))} className={`${inputClass} bg-muted text-muted-foreground`} />}
                        </Field>
                        {text('ownerEmail', 'E-mail do proprietário', 'O desenvolvedor do parceiro. Recebe o convite para criar o acesso.', 'email')}
                        <Field label="Código do autenticador" hint="Criar uma empresa de teste pede a verificação em duas etapas de novo." error={errors.totpCode?.message}>
                          {(p) => (
                            <input {...p} {...form.register('totpCode', { setValueAs: (s: string) => s.replace(/\D/g, '').slice(0, 6) })} inputMode="numeric" autoComplete="one-time-code" maxLength={6}
                              placeholder="6 números" className={`${inputClass} tabular-nums`} />
                          )}
                        </Field>
                      </>
                    ) : (
                      <>
                        {text('key', 'Chave', 'Identifica o tenant no sistema. Ex.: konebras')}
                        {text('legalName', 'Razão social')}
                        {text('tradeName', 'Nome fantasia')}
                        {text('document', 'CNPJ')}
                        {text('host', 'Endereço', 'O DNS precisa apontar para o servidor.')}
                        {text('ownerEmail', 'E-mail do proprietário', 'Recebe o convite para criar o acesso.', 'email')}
                      </>
                    )}
                  </>
                ) : null}
                {step === 'perfil' ? (
                  <ProfileCards
                    profiles={profiles}
                    loading={catalog.isPending}
                    failed={catalog.isError}
                    onRetry={() => void catalog.refetch()}
                    selected={selected}
                    error={profileError}
                    onToggle={(code) => { const [s, seg] = toggleProfile(selected, segments, code); setSelected(s); setSegments(seg); setProfileError(undefined) }}
                  />
                ) : null}
                {step === 'segmento' ? (
                  <SegmentPicker profiles={withSegments} segments={segments} onChange={(code, segment) => setSegments((s) => ({ ...s, [code]: segment }))} />
                ) : null}
                {step === 'plano' ? (
                  <>
                    <Field label="Plano" error={errors.plan?.message}>
                      {(p) => (
                        <select {...p} {...form.register('plan')} className={inputClass}>
                          {(plans.data ?? []).length !== 1 ? <option value="">Padrão</option> : null}
                          {(plans.data ?? []).map((name) => <option key={name} value={name}>{name}</option>)}
                        </select>
                      )}
                    </Field>
                    {uncovered.length > 0 ? (
                      <p role="note" className="rounded-md bg-warn-soft p-3 text-sm text-warn-ink">
                        O plano {planName} não cobre {uncovered.join(', ')}. Esses módulos do perfil vão aparecer com cadeado até o plano mudar ou você liberar na aba Módulos.
                      </p>
                    ) : null}
                  </>
                ) : null}
                <div className="flex justify-end gap-2 pt-2">
                  {index === 0
                    ? <Dialog.Close className={SECONDARY}>Voltar</Dialog.Close>
                    : <button type="button" onClick={() => setStep(steps[index - 1])} className={SECONDARY}>Voltar</button>}
                  <button type="submit" disabled={form.formState.isSubmitting} className={PRIMARY}>
                    {sandbox ? 'Criar empresa de teste' : step === 'plano' ? 'Provisionar' : 'Avançar'}
                  </button>
                </div>
              </form>
            </>
          )}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
