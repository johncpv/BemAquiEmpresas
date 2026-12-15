import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetPartnerHealthQueryKey, savePartnerHealthSettings, useGetPartnerHealth } from '@/api/generated/bemaqui'
import type { PartnerAppPage as PartnerAppView, PartnerHealthItem, PartnerHealthView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { EmptyState, ErrorState, InlineError, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { splitLink } from '@/pages/inicio/agenda'
import { appCardState, lastUseText } from './partner-app'
import {
  BATCH_STATUS_LABELS,
  checkChip,
  CLOSING_STATUS_LABELS,
  competenceLabel,
  daysWithoutText,
  deadlineError,
  HEALTH_EMPTY_TEXT,
  isAnchor,
  missingText,
  severityTone,
} from './partner-health'

const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const card = 'rounded-md border border-border bg-card p-4'

const DEADLINE_DICA = 'Quantos dias úteis o aplicativo tem para mandar o lote de um dia. Passou do prazo e a conta teve extrato no dia, aparece "Falta o lote" aqui e na pauta do Financeiro.'
const CHECKS_DICA = 'Conferências automáticas entre o que o aplicativo manda e o que o ERP já tem: lote com os totais, lote com o extrato e o fechamento do mês com os lotes.'

/**
 * Aba "Saúde" da página do aplicativo parceiro (INT-15): conexão, pendências com o link para a tela dona (CA 3), lote por conta e o que falta (CA 2), fechamento,
 * avisos, conferências do plano §5.3 (CA 5) e as últimas recusas (CA 4). O servidor monta tudo; os valores só vêm para quem tem `finance.view`.
 */
export function PartnerHealthTab({ page }: { page: PartnerAppView }) {
  const query = useGetPartnerHealth(page.clientId, { query: { retry: false } })

  if (query.isPending) {
    return <div className="space-y-3" aria-busy="true">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-20" />)}</div>
  }
  if (query.isError || !query.data) {
    const message = query.error instanceof ApiError && query.error.status === 403 ? 'Você não tem acesso à saúde deste aplicativo.' : 'Tente de novo em instantes.'
    return <ErrorState title="Não foi possível carregar a saúde do aplicativo." message={message} onRetry={() => void query.refetch()} />
  }

  const health = query.data
  return (
    <div className="max-w-4xl space-y-4">
      <ConnectionCard page={page} />
      {health.hasActivity ? (
        <>
          <PendingCard items={health.items} />
          <AccountsCard health={health} />
          <ClosingCard health={health} />
          <WebhooksCard health={health} clientId={page.clientId} />
          <ChecksCard health={health} />
          <RefusalsCard health={health} />
        </>
      ) : (
        <EmptyState title={HEALTH_EMPTY_TEXT} description={`Quando o ${page.name} mandar o primeiro lote, fechamento ou cadastro, a saúde da integração aparece aqui.`} />
      )}
      <SettingsCard health={health} clientId={page.clientId} />
    </div>
  )
}

function ConnectionCard({ page }: { page: PartnerAppView }) {
  const connection = page.connection ?? null
  const state = appCardState({ appStatus: page.appStatus, connection }, page.name)
  const lastUse = lastUseText(connection?.lastUsedAt)
  return (
    <section aria-labelledby="saude-conexao" className={card}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="saude-conexao" className="text-base font-semibold">Conexão</h2>
        <StatusChip tone={state.tone}>{state.chip}</StatusChip>
      </div>
      {connection && connection.status !== 'Revoked' ? (
        <p className="mt-2 text-sm text-muted-foreground">Autorização vale até <span className="tabular-nums">{formatDateTime(connection.reconsentDueAt)}</span>.</p>
      ) : (
        <p className="mt-2 text-sm text-muted-foreground">O {page.name} não está conectado. Conecte na aba Visão geral.</p>
      )}
      {lastUse ? <p className="mt-1 text-sm tabular-nums text-muted-foreground">{lastUse}</p> : null}
    </section>
  )
}

function ItemAction({ item }: { item: PartnerHealthItem }) {
  if (!item.link) return null
  if (isAnchor(item.link)) {
    return <a href={item.link} className={secondary + ' inline-flex items-center'}>{item.action}</a>
  }
  const { to, search } = splitLink(item.link)
  return <Link to={to as never} search={search as never} className={secondary + ' inline-flex items-center'}>{item.action}</Link>
}

function PendingCard({ items }: { items: readonly PartnerHealthItem[] }) {
  return (
    <section aria-labelledby="saude-pendencias" className={card}>
      <h2 id="saude-pendencias" className="text-base font-semibold">Pendências</h2>
      {items.length === 0 ? (
        <p className="mt-2 text-sm text-muted-foreground">Tudo em dia: nenhum lote faltando, nenhuma chave sem mapa e nenhum aviso parado.</p>
      ) : (
        <ul className="mt-2 divide-y divide-border">
          {items.map((item, i) => (
            <li key={item.code + i} className={'flex flex-wrap items-center gap-2 py-2 ' + (item.severity === 'Critical' ? 'border-l-4 border-l-crit pl-2' : item.severity === 'Warning' ? 'border-l-4 border-l-warn pl-2' : '')}>
              <StatusChip tone={severityTone(item.severity)}>{item.severity === 'Critical' ? 'Impede o fechamento' : item.severity === 'Warning' ? 'Atenção' : 'Informação'}</StatusChip>
              <span className="flex-1 text-sm">{item.text}</span>
              <ItemAction item={item} />
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function AccountsCard({ health }: { health: PartnerHealthView }) {
  return (
    <section aria-labelledby="saude-lotes" className={card}>
      <h2 id="saude-lotes" className="text-base font-semibold">Lote por conta</h2>
      {health.accounts.length === 0 ? (
        <p className="mt-2 text-sm text-muted-foreground">Nenhum lote nos últimos 90 dias.</p>
      ) : (
        <ul className="mt-2 divide-y divide-border">
          {health.accounts.map((a) => {
            const missing = missingText(a.missingDates)
            const without = daysWithoutText(a.businessDaysWithoutBatch)
            return (
              <li key={a.bankAccountId} className="flex flex-wrap items-center gap-x-4 gap-y-1 py-2 text-sm">
                <span className="font-semibold">{a.name}</span>
                <span className="tabular-nums">Último lote: {a.lastBatchDate ? formatDate(a.lastBatchDate) : '—'}</span>
                {a.lastBatchStatus ? <StatusChip tone={a.lastBatchStatus === 'Reconciled' || a.lastBatchStatus === 'CheckedWithoutStatement' ? 'ok' : 'info'}>{BATCH_STATUS_LABELS[a.lastBatchStatus] ?? a.lastBatchStatus}</StatusChip> : null}
                {a.lastNet != null ? <span className="tabular-nums">Líquido {formatMoney(a.lastNet)}</span> : null}
                {without ? <span className="tabular-nums text-muted-foreground">{without}</span> : null}
                {missing ? <StatusChip tone="crit">{missing}</StatusChip> : null}
              </li>
            )
          })}
        </ul>
      )}
    </section>
  )
}

function ClosingCard({ health }: { health: PartnerHealthView }) {
  const c = health.closing
  const open = competenceLabel(c.openCompetence)
  return (
    <section aria-labelledby="saude-fechamento" className={card}>
      <h2 id="saude-fechamento" className="text-base font-semibold">Fechamento de competência</h2>
      <dl className="mt-2 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
        <dt className="text-muted-foreground">Competência aberta</dt>
        <dd className="tabular-nums">{open ? `${open}${c.openCompetenceLate ? ' (o mês já acabou)' : ''}` : 'Nenhum fechamento recebido ainda'}</dd>
        <dt className="text-muted-foreground">Último fechamento</dt>
        <dd className="tabular-nums">
          {c.lastCompetence ? `${competenceLabel(c.lastCompetence)} · ${CLOSING_STATUS_LABELS[c.lastStatus ?? ''] ?? c.lastStatus}` : '—'}
          {c.lastReceivedAt ? ` · recebido em ${formatDateTime(c.lastReceivedAt)}` : ''}
          {c.lastResult != null ? ` · resultado ${formatMoney(c.lastResult)}` : ''}
        </dd>
        <dt className="text-muted-foreground">Recusas em 30 dias</dt>
        <dd className="tabular-nums">{c.refusedLast30Days}</dd>
        <dt className="text-muted-foreground">Títulos recusados em 7 dias</dt>
        <dd className="tabular-nums">{health.receivablesRefusedLast7Days}</dd>
        <dt className="text-muted-foreground">Chaves sem mapa</dt>
        <dd className="tabular-nums">{health.pendingKeys}</dd>
      </dl>
    </section>
  )
}

function WebhooksCard({ health, clientId }: { health: PartnerHealthView; clientId: string }) {
  const w = health.webhooks
  return (
    <section aria-labelledby="saude-avisos" className={card}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="saude-avisos" className="text-base font-semibold">Avisos do ERP ao aplicativo</h2>
        {w.subscribed ? <StatusChip tone={w.failed > 0 ? 'crit' : 'ok'}>{w.failed > 0 ? `${w.failed} parados` : 'Funcionando'}</StatusChip> : <StatusChip tone="neutral">Não recebe avisos</StatusChip>}
      </div>
      {w.lastSuccessAt ? <p className="mt-2 text-sm tabular-nums text-muted-foreground">Última entrega em {formatDateTime(w.lastSuccessAt)}.</p> : null}
      {w.failingSince ? <p className="mt-1 text-sm tabular-nums text-muted-foreground">Falhando desde {formatDateTime(w.failingSince)}.</p> : null}
      {w.subscribed ? (
        <Link to="/app/configuracoes/integracoes/aplicativos/$clientId" params={{ clientId }} search={{ aba: 'eventos-enviados' } as never} className={secondary + ' mt-3 inline-flex items-center'}>
          Ver eventos enviados
        </Link>
      ) : null}
    </section>
  )
}

function ChecksCard({ health }: { health: PartnerHealthView }) {
  const competence = competenceLabel(health.closing.lastCompetence)
  return (
    <section aria-labelledby="saude-conferencias" className={card}>
      <div className="flex items-center gap-2">
        <h2 id="saude-conferencias" className="text-base font-semibold">Conferências</h2>
        <Dica texto={CHECKS_DICA} />
      </div>
      {competence ? <p className="mt-1 text-sm text-muted-foreground">As do fechamento são do último recebido ({competence}).</p> : null}
      <ul className="mt-2 divide-y divide-border">
        {health.checks.map((check) => {
          const chip = checkChip(check, formatMoney)
          return (
            <li key={check.code} className="flex flex-wrap items-center gap-2 py-2 text-sm">
              <span className="min-w-48 font-semibold">{check.label}</span>
              <StatusChip tone={chip.tone}>{chip.chip}</StatusChip>
              <span className="flex-1 text-muted-foreground">{check.message}</span>
            </li>
          )
        })}
      </ul>
      {!health.canSeeValues ? <p className="mt-2 text-sm text-muted-foreground">Os valores aparecem para quem tem acesso ao Financeiro.</p> : null}
    </section>
  )
}

function RefusalsCard({ health }: { health: PartnerHealthView }) {
  return (
    <section id="ultimas-recusas" aria-labelledby="saude-recusas" className={card}>
      <h2 id="saude-recusas" className="text-base font-semibold">Últimas recusas</h2>
      {health.refusals.length === 0 ? (
        <p className="mt-2 text-sm text-muted-foreground">Nenhuma chamada recusada nos últimos 30 dias.</p>
      ) : (
        <div className="mt-2 overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead className="text-muted-foreground">
              <tr><th className="py-1 pr-3 font-medium">Quando</th><th className="py-1 pr-3 font-medium">Rota</th><th className="py-1 pr-3 font-medium">Código</th><th className="py-1 font-medium">Mensagem</th></tr>
            </thead>
            <tbody className="divide-y divide-border">
              {health.refusals.map((r, i) => (
                <tr key={r.at + i}>
                  <td className="py-1 pr-3 tabular-nums">{formatDateTime(r.at)}</td>
                  <td className="py-1 pr-3 break-all font-mono text-xs">{r.method} {r.route}</td>
                  <td className="py-1 pr-3 font-mono text-xs">{r.code} <span className="tabular-nums text-muted-foreground">({r.status})</span></td>
                  <td className="py-1">{r.message}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}

function SettingsCard({ health, clientId }: { health: PartnerHealthView; clientId: string }) {
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [value, setValue] = useState(String(health.missingBatchBusinessDays))
  const [error, setError] = useState<string>()
  const [saving, setSaving] = useState(false)
  const save = async () => {
    const invalid = deadlineError(value)
    if (invalid) {
      setError(invalid)
      return
    }
    setSaving(true)
    setError(undefined)
    try {
      const view = await savePartnerHealthSettings(clientId, { missingBatchBusinessDays: Number(value) })
      client.setQueryData(getGetPartnerHealthQueryKey(clientId), view)
      setEditing(false)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar o prazo. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <section aria-labelledby="saude-prazo" className={card}>
      <div className="flex items-center gap-2">
        <h2 id="saude-prazo" className="text-base font-semibold">Prazo do lote</h2>
        <Dica texto={DEADLINE_DICA} />
      </div>
      {editing ? (
        <div className="mt-2 flex flex-wrap items-end gap-2">
          <label className="space-y-1 text-sm font-medium">
            Dias úteis
            <input type="number" min={1} max={10} value={value} onChange={(e) => setValue(e.target.value)} aria-describedby="saude-prazo-erro"
              className="block min-h-11 w-24 rounded-md border border-input bg-background px-2 py-2 text-sm tabular-nums" />
          </label>
          <button type="button" onClick={() => void save()} disabled={saving} className={'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'}>Salvar prazo</button>
          <button type="button" onClick={() => { setEditing(false); setError(undefined); setValue(String(health.missingBatchBusinessDays)) }} className={secondary}>Cancelar</button>
          <InlineError id="saude-prazo-erro" message={error} />
        </div>
      ) : (
        <div className="mt-2 flex flex-wrap items-center gap-2 text-sm">
          <span className="tabular-nums">{health.missingBatchBusinessDays} {health.missingBatchBusinessDays === 1 ? 'dia útil' : 'dias úteis'} para o lote de um dia chegar.</span>
          {health.canEditSettings ? <button type="button" onClick={() => setEditing(true)} className={secondary}>Alterar prazo</button> : null}
        </div>
      )}
    </section>
  )
}
