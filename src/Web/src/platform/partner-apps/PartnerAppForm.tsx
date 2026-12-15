import { useEffect, useMemo, useRef } from 'react'
import { Controller } from 'react-hook-form'
import type { PartnerAppDetail, PartnerAppInput, PartnerAppOptions } from '@/api/generated/model'
import { Field, FormError, FormSection } from '@/components/form/form'
import { applyServerErrors, inputClass, useZodForm } from '@/components/form/form-utils'
import { Dica } from '@/help/Dica'
import { z } from '@/lib/zod'
import { CLIENT_ID_PATTERN, suggestClientId } from './partner-app-rules'

const https = (message: string) => z.string().trim().max(500, 'Use até 500 caracteres.').refine((v) => /^https:\/\/[^\s@]+$/i.test(v), message)

const schema = z.object({
  name: z.string().trim().min(2, 'Informe um nome de 2 a 100 caracteres.').max(100, 'Informe um nome de 2 a 100 caracteres.'),
  clientId: z.string().trim().regex(CLIENT_ID_PATTERN, 'Use de 3 a 40 letras minúsculas, números, ponto, hífen ou sublinhado, começando por letra ou número.'),
  description: z.string().max(500, 'Use até 500 caracteres.'),
  technicalContactName: z.string().trim().min(1, 'Informe o nome do contato técnico.').max(120, 'Use até 120 caracteres.'),
  technicalContactEmail: z.string().trim().email('Informe um e-mail válido.').max(320, 'Use até 320 caracteres.'),
  technicalContactPhone: z.string().trim().max(32, 'Use até 32 caracteres.'),
  startUrl: https('Informe um endereço https completo.'),
  redirectUris: z.string().refine((v) => lines(v).length >= 1 && lines(v).length <= 10, 'Informe de 1 a 10 endereços de retorno, um por linha.')
    .refine((v) => lines(v).every((u) => /^https:\/\/[^\s#*@]+$/i.test(u)), 'Use https completo, sem #, sem * e sem usuário e senha.'),
  webhookUrl: z.string().trim().refine((v) => v === '' || /^https:\/\/[^\s@]+$/i.test(v), 'Use um endereço https público, ou deixe vazio.'),
  requiresPairing: z.boolean(),
  allowedScopes: z.array(z.string()).min(1, 'Escolha pelo menos um escopo.'),
  eventTypes: z.array(z.string()),
})

type Values = z.infer<typeof schema>

function lines(value: string): string[] {
  return value.split('\n').map((l) => l.trim()).filter(Boolean)
}

function toInput(v: Values): PartnerAppInput {
  return {
    clientId: v.clientId.trim(),
    name: v.name.trim(),
    description: v.description,
    technicalContactName: v.technicalContactName.trim(),
    technicalContactEmail: v.technicalContactEmail.trim(),
    technicalContactPhone: v.technicalContactPhone.trim() || null,
    startUrl: v.startUrl.trim(),
    redirectUris: lines(v.redirectUris),
    webhookUrl: v.webhookUrl.trim(),
    requiresPairing: v.requiresPairing,
    allowedScopes: v.allowedScopes,
    eventTypes: v.webhookUrl.trim() ? v.eventTypes : [],
  }
}

function defaults(app?: PartnerAppDetail): Values {
  return {
    name: app?.name ?? '',
    clientId: app?.clientId ?? '',
    description: app?.description ?? '',
    technicalContactName: app?.technicalContactName ?? '',
    technicalContactEmail: app?.technicalContactEmail ?? '',
    technicalContactPhone: app?.technicalContactPhone ?? '',
    startUrl: app?.startUrl ?? '',
    redirectUris: (app?.redirectUris ?? []).join('\n'),
    webhookUrl: app?.webhookUrl ?? '',
    requiresPairing: app?.requiresPairing ?? false,
    allowedScopes: [...(app?.allowedScopes ?? [])],
    eventTypes: [...(app?.eventTypes ?? [])],
  }
}

interface PartnerAppFormProps {
  options: PartnerAppOptions
  /** Sem aplicativo: criação (o identificador é sugerido a partir do nome e pode ser trocado). */
  app?: PartnerAppDetail
  submitLabel: string
  busyLabel: string
  /** Aviso do que a troca causa nas empresas conectadas (CA 7), quando o aplicativo já saiu de Rascunho. */
  effects?: boolean
  onSubmit: (input: PartnerAppInput) => Promise<void>
}

/** Cadastro do aplicativo parceiro (INT-11 CA 5 a 7): as mesmas regras do servidor, antecipadas; a palavra final é da API (422 por campo). */
export function PartnerAppForm({ options, app, submitLabel, busyLabel, effects, onSubmit }: PartnerAppFormProps) {
  const form = useZodForm(schema, { defaultValues: defaults(app) })
  const { errors, isSubmitting } = form.formState
  const creating = !app
  const touchedId = useRef(false)
  const name = form.watch('name')
  const scopes = form.watch('allowedScopes')
  const webhook = form.watch('webhookUrl')

  // CA 5: o identificador vem sugerido a partir do nome até a pessoa mexer nele.
  useEffect(() => {
    if (creating && !touchedId.current) form.setValue('clientId', suggestClientId(name))
  }, [creating, name, form])

  const groups = useMemo(() => {
    const byModule = new Map<string, typeof options.scopes>()
    for (const s of options.scopes) byModule.set(s.moduleName, [...(byModule.get(s.moduleName) ?? []), s])
    return [...byModule.entries()]
  }, [options])
  const events = options.eventTypes.filter((e) => !e.scope || scopes.includes(e.scope))

  const submit = form.handleSubmit(async (v) => {
    try {
      await onSubmit(toInput(v))
    } catch (e) {
      applyServerErrors(form, e)
    }
  })

  return (
    <form onSubmit={(e) => void submit(e)} noValidate className="space-y-5">
      <FormError message={errors.root?.server?.message} />
      <FormSection title="Identificação">
        <Field label="Nome" required error={errors.name?.message} hint="É o nome que o Proprietário vê ao autorizar.">
          {(p) => <input {...p} {...form.register('name')} className={inputClass} />}
        </Field>
        <Field label="Identificador (client_id)" required error={errors.clientId?.message} dica={creating ? 'O identificador não muda depois de criado. O parceiro o usa em toda chamada.' : undefined}>
          {(p) => (
            <span className="flex items-center gap-2">
              <input {...p} {...form.register('clientId', { onChange: () => { touchedId.current = true } })} readOnly={!creating} spellCheck={false} className={`${inputClass} font-mono`} />
              {creating ? null : <Dica nome="Identificador" texto="O identificador não muda depois de criado. O parceiro o usa em toda chamada." />}
            </span>
          )}
        </Field>
        <Field label="Descrição" error={errors.description?.message} hint="Até 500 caracteres. Aparece na página do aplicativo para a empresa.">
          {(p) => <textarea {...p} {...form.register('description')} rows={3} className={inputClass} />}
        </Field>
      </FormSection>

      <FormSection title="Contato técnico">
        <Field label="Nome" required error={errors.technicalContactName?.message}>
          {(p) => <input {...p} {...form.register('technicalContactName')} className={inputClass} />}
        </Field>
        <Field label="E-mail" required error={errors.technicalContactEmail?.message}>
          {(p) => <input {...p} {...form.register('technicalContactEmail')} type="email" className={inputClass} />}
        </Field>
        <Field label="Telefone" error={errors.technicalContactPhone?.message}>
          {(p) => <input {...p} {...form.register('technicalContactPhone')} inputMode="tel" className={inputClass} />}
        </Field>
      </FormSection>

      <FormSection title="Conexão">
        <Field label="Início da conexão" required error={errors.startUrl?.message} dica="O endereço https do parceiro onde o Conectar começa.">
          {(p) => <input {...p} {...form.register('startUrl')} placeholder="https://" className={inputClass} />}
        </Field>
        <Field label="Endereços de retorno" required error={errors.redirectUris?.message} hint="Um por linha, de 1 a 10."
          dica="O endereço exato para onde o ERP devolve a pessoa depois de autorizar. Tem de ser igual, letra por letra.">
          {(p) => <textarea {...p} {...form.register('redirectUris')} rows={3} spellCheck={false} className={`${inputClass} font-mono text-xs`} />}
        </Field>
        <Controller control={form.control} name="requiresPairing" render={({ field }) => (
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={field.value} onChange={(e) => field.onChange(e.target.checked)} />
            Exige código de pareamento
            <Dica nome="Código de pareamento" texto="Marque só se o parceiro gera um código para a pessoa digitar ao conectar." />
          </label>
        )} />
      </FormSection>

      <FormSection title="Avisos">
        <Field label="Endereço de avisos" error={errors.webhookUrl?.message} hint="Opcional. Não pode ser o da plataforma nem o de uma empresa do BemAqui.">
          {(p) => <input {...p} {...form.register('webhookUrl')} placeholder="https://" className={inputClass} />}
        </Field>
        {webhook.trim() ? (
          <fieldset className="space-y-1">
            <legend className="text-sm font-medium">Tipos de aviso</legend>
            {events.length === 0 ? <p className="text-sm text-muted-foreground">Marque um escopo que tenha avisos.</p> : null}
            <Controller control={form.control} name="eventTypes" render={({ field }) => (
              <div className="grid gap-1 sm:grid-cols-2">
                {events.map((e) => (
                  <label key={e.type} className="flex items-center gap-2 text-sm">
                    <input type="checkbox" checked={field.value.includes(e.type)}
                      onChange={(ev) => field.onChange(ev.target.checked ? [...field.value, e.type] : field.value.filter((t) => t !== e.type))} />
                    {e.label}
                  </label>
                ))}
              </div>
            )} />
            {errors.eventTypes?.message ? <p className="text-sm text-crit-ink">{errors.eventTypes.message}</p> : null}
          </fieldset>
        ) : null}
      </FormSection>

      <FormSection title="Escopos">
        <Controller control={form.control} name="allowedScopes" render={({ field }) => (
          <div className="space-y-3">
            {groups.map(([moduleName, items]) => (
              <fieldset key={moduleName} className="space-y-1">
                <legend className="text-sm font-medium">{moduleName}</legend>
                {items.map((s) => (
                  <label key={s.code} className="flex items-center gap-2 text-sm">
                    <input type="checkbox" checked={field.value.includes(s.code)}
                      onChange={(ev) => field.onChange(ev.target.checked ? [...field.value, s.code] : field.value.filter((c) => c !== s.code))} />
                    {s.text}
                  </label>
                ))}
              </fieldset>
            ))}
          </div>
        )} />
        {errors.allowedScopes?.message ? <p role="alert" className="text-sm text-crit-ink">{errors.allowedScopes.message}</p> : null}
      </FormSection>

      {effects ? (
        <div role="note" className="space-y-1 rounded-md bg-warn-soft p-3 text-sm text-warn-ink">
          <p className="font-semibold">O que a troca causa nas empresas conectadas</p>
          <ul className="list-disc space-y-0.5 pl-5">
            <li>Tirar um escopo ou um tipo de aviso vale na chamada e no aviso seguintes.</li>
            <li>Acrescentar um escopo não muda a conexão: o Proprietário autoriza de novo.</li>
            <li>As empresas já conectadas param de receber avisos até autorizarem de novo se o endereço de avisos mudar. Nada é enviado ao endereço antigo.</li>
            <li>Tirar um endereço de retorno recusa, a partir daí, a autorização que o use.</li>
          </ul>
        </div>
      ) : null}

      <div className="flex justify-end">
        <button type="submit" disabled={isSubmitting} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">
          {isSubmitting ? busyLabel : submitLabel}
        </button>
      </div>
    </form>
  )
}
