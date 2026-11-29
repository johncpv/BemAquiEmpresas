import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetWhatsAppSettingsQueryKey, updateWhatsAppSettings, useGetWhatsAppSettings } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, InlineError, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useNavigation } from '@/navigation/navigation-context'
import { Can } from '@/pages/ModuleGate'
import { ModuleNotReleased } from '@/pages/ModulePage'
import { PageHeading } from '@/shell/PageHeading'
import { CONECTA_MODULE } from './conecta'
import { IntegrationsNav } from './IntegrationsNav'
import { channelState, costText, messageStatus, templateName } from './whatsapp'

const primary = 'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'

/**
 * Configurações → Integrações → WhatsApp (ATD-06a CA 6): "WhatsApp oficial pelo Conecta" com a situação, o que falta (conectar, autorizar de novo,
 * ativar o WhatsApp oficial no Conecta), o custo, o "Enviar avisos pelo WhatsApp do Conecta" (settings.edit e 2FA de novo, pedido pelo servidor),
 * os limites do dia e as mensagens recentes com o telefone mascarado.
 */
export function WhatsAppPage() {
  const query = useGetWhatsAppSettings({ query: { retry: false } })
  const client = useQueryClient()
  const { tenantName } = useNavigation()
  const [error, setError] = useState<string>()

  if (query.error instanceof ApiError && query.error.code === 'module_not_released') return <ModuleNotReleased module={CONECTA_MODULE} />

  const view = query.data
  const state = view ? channelState(view) : null

  const save = async (enabled: boolean) => {
    setError(undefined)
    try {
      const next = await updateWhatsAppSettings({ enabled })
      client.setQueryData(getGetWhatsAppSettingsQueryKey(), next)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar agora. Tente de novo.')
      throw e
    }
  }

  return (
    <>
      <PageHeading title="WhatsApp" description="Avisos do ERP pelo WhatsApp oficial que a empresa já usa no Conecta, sem contratar outro parceiro." />
      <IntegrationsNav />
      {query.isPending ? (
        <div className="space-y-3" aria-busy="true">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-20" />)}</div>
      ) : query.isError || !view || !state ? (
        <ErrorState title="Não foi possível carregar o WhatsApp." onRetry={() => void query.refetch()} />
      ) : (
        <div className="max-w-3xl space-y-4">
          <section aria-labelledby="wa-situacao" className={'rounded-md border border-border bg-card p-4 ' + (state.tone === 'warn' ? 'border-l-4 border-l-warn' : '')}>
            <div className="flex flex-wrap items-center gap-2">
              <h2 id="wa-situacao" className="text-base font-semibold">WhatsApp oficial pelo Conecta</h2>
              <StatusChip tone={state.tone}>{state.text}</StatusChip>
            </div>
            <p className="mt-2 text-sm text-muted-foreground">{costText(tenantName)}</p>
            <ol className="mt-3 space-y-1 text-sm">
              <li>{view.connection === 'none' ? '1. Conecte o Conecta.' : '1. Conecta conectado.'}</li>
              <li>{view.ready ? '2. Conecta autorizado a mandar WhatsApp.' : '2. Autorize de novo para o Conecta mandar WhatsApp.'}</li>
              <li className="flex items-center gap-2">
                <span>3. Ative o WhatsApp oficial no Conecta.</span>
                <Dica texto="O número oficial da empresa é cadastrado no Conecta. Sem ele, o Conecta não consegue entregar as mensagens que o ERP pede." />
              </li>
            </ol>
            {view.nextStep ? (
              <p className="mt-3 text-sm">
                <Link to="/app/configuracoes/integracoes/conecta" className="font-semibold text-primary underline">{view.nextStep}</Link>
              </p>
            ) : null}
            <Can perm="settings.edit">
              <div className="mt-3 flex flex-wrap gap-2">
                {view.enabled ? (
                  <ConfirmDialog
                    verb="Desligar"
                    done="Desligado"
                    destructive
                    title="Desligar os avisos pelo WhatsApp?"
                    description="As mensagens que ainda não saíram falham com o motivo. Você pode ligar de novo quando quiser."
                    onConfirm={() => save(false)}
                    trigger={<button type="button" className={secondary}>Desligar</button>}
                  />
                ) : (
                  <ConfirmDialog
                    verb="Ligar"
                    done="Ligado"
                    title="Enviar avisos pelo WhatsApp do Conecta?"
                    description={costText(tenantName) + ' Vamos pedir o código do autenticador.'}
                    preconditions={[{ ok: view.ready, text: 'Antes, o Conecta precisa estar conectado e autorizado a mandar WhatsApp.' }]}
                    onConfirm={() => save(true)}
                    trigger={<button type="button" className={primary}>Enviar avisos pelo WhatsApp do Conecta</button>}
                  />
                )}
              </div>
              <InlineError id="wa-erro" message={error} />
            </Can>
          </section>

          <section aria-labelledby="wa-limites" className="rounded-md border border-border bg-card p-4">
            <div className="flex items-center gap-2">
              <h2 id="wa-limites" className="text-base font-semibold">Limites do dia</h2>
              <Dica texto="Passou do limite, a mensagem fica para o dia seguinte e os Proprietários recebem um aviso: volume fora do normal pode ser abuso." />
            </div>
            <p className="mt-2 text-sm tabular-nums">
              {view.sentToday} de {view.dailyCap} mensagens hoje · até {view.recipientCap} por telefone por dia
            </p>
          </section>

          <section aria-labelledby="wa-recentes" className="rounded-md border border-border bg-card p-4">
            <h2 id="wa-recentes" className="text-base font-semibold">Mensagens recentes</h2>
            {view.recent.length === 0 ? (
              <p className="mt-2 text-sm text-muted-foreground">
                Nenhuma mensagem ainda. Quando o atendente do Conecta pedir um código de verificação pelo telefone, ele aparece aqui.
              </p>
            ) : (
              <ul className="mt-2 divide-y divide-border text-sm">
                {view.recent.map((m) => {
                  const status = messageStatus(m.status)
                  return (
                    <li key={m.id} className="flex flex-wrap items-center gap-2 py-2">
                      <span className="font-mono tabular-nums">{m.to}</span>
                      <span>{templateName(m.template)}</span>
                      <StatusChip tone={status.tone}>{status.text}</StatusChip>
                      <span className="tabular-nums text-muted-foreground">{formatDateTime(m.createdAt)}</span>
                      {m.error ? <span className="w-full text-muted-foreground">{m.error}</span> : null}
                    </li>
                  )
                })}
              </ul>
            )}
          </section>
        </div>
      )}
    </>
  )
}
