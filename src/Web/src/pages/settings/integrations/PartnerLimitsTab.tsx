import { useQueryClient } from '@tanstack/react-query'
import { Link, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { getGetPartnerLimitsQueryKey, savePartnerLimits, useGetPartnerLimits } from '@/api/generated/bemaqui'
import type { PartnerLimitView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { ErrorState, InlineError, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate, formatDateTime, formatMoney } from '@/lib/format'
import { formFrom, isLoosening, LIMIT_DICAS, limitErrors, type LimitForm, toInput, usageText } from './partner-limits'

const primary = 'min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'min-h-11 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const card = 'rounded-md border border-border bg-card p-4'
const input = 'block min-h-11 w-40 rounded-md border border-input bg-background px-2 py-2 text-sm tabular-nums'

/**
 * Aba "Limites de baixa" da página do aplicativo parceiro (INT-18 CA 1, 4, 5, 11 e 30): o teto diário de baixas, cancelamentos e reduções que o aplicativo faz
 * sozinho, o uso de hoje, a estatística dos últimos 3 meses e a sugestão. Ler com `partner_apps.view`; os valores só com `finance.view`; alterar com
 * `partner_apps.set_limits` e o código do 2FA (pedido pelo cliente HTTP); afrouxar também pede `finance.approve`. O servidor confere tudo de novo.
 */
export function PartnerLimitsTab({ clientId }: { clientId: string }) {
  const query = useGetPartnerLimits(clientId, { query: { retry: false } })
  const search = useSearch({ strict: false }) as { sugestao?: string }

  if (query.isPending) {
    return <div className="space-y-3" aria-busy="true">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-24" />)}</div>
  }
  if (query.isError || !query.data) {
    const message = query.error instanceof ApiError && query.error.status === 403 ? 'Você não tem acesso aos limites deste aplicativo.' : 'Tente de novo em instantes.'
    return <ErrorState title="Não foi possível carregar os limites de baixa." message={message} onRetry={() => void query.refetch()} />
  }

  return (
    <div className="max-w-3xl space-y-4">
      <LimitCard view={query.data} clientId={clientId} withSuggestion={search.sugestao === '1'} />
      <StatsCard view={query.data} />
    </div>
  )
}

function LimitCard({ view, clientId, withSuggestion }: { view: PartnerLimitView; clientId: string; withSuggestion: boolean }) {
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const [editing, setEditing] = useState(withSuggestion && view.canEdit && view.suggestion != null)
  const [form, setForm] = useState<LimitForm>(() => formFrom(view, withSuggestion))
  const [errors, setErrors] = useState<Partial<Record<keyof LimitForm, string>>>({})
  const [error, setError] = useState<string>()
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState(false)
  const [today] = useState(() => new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' }))

  const body = toInput(form, view.valuesHidden)
  const loosening = editing && isLoosening(view, body)
  const blockedLoosen = loosening && !view.canLoosen

  const start = (suggest: boolean) => {
    setForm(formFrom(view, suggest))
    setErrors({})
    setError(undefined)
    setSaved(false)
    setEditing(true)
  }

  const save = async () => {
    const found = limitErrors(form, view.valuesHidden)
    setErrors(found)
    if (Object.keys(found).length > 0) return
    setSaving(true)
    setError(undefined)
    try {
      const next = await savePartnerLimits(clientId, body, idempotency.options)
      client.setQueryData(getGetPartnerLimitsQueryKey(clientId), next)
      idempotency.renew()
      setEditing(false)
      setSaved(true)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar os limites. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }

  const field = (key: 'dailyCount' | 'dailyAmount' | 'singleAmount', label: string, money: boolean) => (
    <label className="space-y-1 text-sm font-medium">
      {label}
      <input inputMode={money ? 'decimal' : 'numeric'} value={form[key]} onChange={(e) => setForm({ ...form, [key]: e.target.value })} disabled={!form.enabled}
        aria-invalid={!!errors[key]} aria-describedby={`limite-${key}-erro`} className={input} />
      <InlineError id={`limite-${key}-erro`} message={errors[key]} />
    </label>
  )

  return (
    <section aria-labelledby="limites-teto" className={card}>
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="limites-teto" className="text-base font-semibold">Limites de baixa automática</h2>
        <Dica nome="Teto de baixas" texto={LIMIT_DICAS.teto} />
        <StatusChip tone={view.enabled ? 'ok' : 'warn'}>{view.enabled ? 'Teto ligado' : 'Teto desligado'}</StatusChip>
        {view.pendingCount > 0 ? (
          <Link to="/app/financeiro/baixas-de-aplicativos" search={{ aplicativo: clientId } as never} className="text-sm font-semibold text-primary hover:underline">
            {view.pendingCount === 1 ? '1 operação aguardando aprovação' : `${view.pendingCount} operações aguardando aprovação`}
          </Link>
        ) : null}
      </div>

      {view.startsOn && view.startsOn > today ? (
        <p className="mt-2 text-sm text-muted-foreground">O teto passa a valer em <span className="tabular-nums">{formatDate(view.startsOn)}</span>. Até lá, vale só o aviso do volume do dia.</p>
      ) : null}

      {editing ? (
        <div className="mt-3 space-y-3">
          <label className="flex items-center gap-2 text-sm font-medium">
            <input type="checkbox" checked={form.enabled} onChange={(e) => setForm({ ...form, enabled: e.target.checked })} className="size-5" />
            Ligar o teto de baixas automáticas
          </label>
          {!form.enabled ? (
            <p role="alert" className="rounded-md border border-border border-l-4 border-l-warn bg-card p-3 text-sm">
              Com o teto desligado, o aplicativo dá baixa, cancela e reduz qualquer valor sem aprovação. Só o aviso do volume do dia continua.
            </p>
          ) : null}
          <div className="flex flex-wrap gap-4">
            {field('dailyCount', 'Baixas por dia', false)}
            {view.valuesHidden ? null : field('dailyAmount', 'Valor total por dia (R$)', true)}
            {view.valuesHidden ? null : field('singleAmount', 'Valor máximo de uma baixa (R$)', true)}
          </div>
          {view.valuesHidden ? <p className="text-sm text-muted-foreground">Os valores aparecem e mudam só para quem tem acesso ao Financeiro.</p> : null}
          {loosening ? (
            <p className="flex items-center gap-2 text-sm text-muted-foreground">
              {view.canLoosen ? 'Você está afrouxando o teto. O Proprietário é avisado.' : 'Afrouxar o teto (subir um limite ou desligar) pede quem aprova em Caixa e pagamentos.'}
              <Dica nome="Alçada" texto={LIMIT_DICAS.alcada} />
            </p>
          ) : null}
          <div className="flex flex-wrap gap-2">
            <button type="button" onClick={() => void save()} disabled={saving || blockedLoosen} className={primary}>Salvar limites</button>
            <button type="button" onClick={() => { setEditing(false); setError(undefined); setErrors({}) }} className={secondary}>Cancelar</button>
          </div>
          <InlineError id="limites-erro" message={error} />
        </div>
      ) : (
        <div className="mt-3 space-y-2 text-sm">
          {saved ? <p role="status" className="font-semibold">Limites salvos.</p> : null}
          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
            <dt className="text-muted-foreground">Baixas por dia</dt>
            <dd className="tabular-nums">{view.dailyCount}</dd>
            {view.valuesHidden ? null : (
              <>
                <dt className="text-muted-foreground">Valor total por dia</dt>
                <dd className="tabular-nums">{view.dailyAmount != null ? formatMoney(view.dailyAmount) : '—'}</dd>
                <dt className="text-muted-foreground">Valor máximo de uma baixa</dt>
                <dd className="tabular-nums">{view.singleAmount != null ? formatMoney(view.singleAmount) : '—'}</dd>
              </>
            )}
            <dt className="text-muted-foreground">Uso de hoje</dt>
            <dd className="tabular-nums">{usageText(view, formatMoney)}</dd>
            {view.changedAt ? (
              <>
                <dt className="text-muted-foreground">Última alteração</dt>
                <dd className="tabular-nums">{formatDateTime(view.changedAt)}{view.changedByName ? ` por ${view.changedByName}` : ''}</dd>
              </>
            ) : null}
          </dl>
          {view.valuesHidden ? <p className="text-muted-foreground">Os valores aparecem para quem tem acesso ao Financeiro.</p> : null}
          {view.canEdit ? (
            <div className="flex flex-wrap gap-2 pt-1">
              <button type="button" onClick={() => start(false)} className={secondary}>Alterar limites</button>
              {view.suggestion ? <button type="button" onClick={() => start(true)} className={secondary}>Usar a sugestão</button> : null}
            </div>
          ) : null}
        </div>
      )}
    </section>
  )
}

function StatsCard({ view }: { view: PartnerLimitView }) {
  const stats = view.stats
  return (
    <section aria-labelledby="limites-historico" className={card}>
      <div className="flex items-center gap-2">
        <h2 id="limites-historico" className="text-base font-semibold">Últimos 3 meses</h2>
        <Dica nome="p95" texto={LIMIT_DICAS.p95} />
      </div>
      {!stats ? (
        <p className="mt-2 text-sm text-muted-foreground">{view.noHistoryMessage ?? 'Ainda não há baixas deste aplicativo para sugerir um teto.'}</p>
      ) : (
        <>
          <div className="mt-2 overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="text-muted-foreground">
                <tr><th className="py-1 pr-3 font-medium" /><th className="py-1 pr-3 text-right font-medium">Média</th><th className="py-1 pr-3 text-right font-medium">p95</th><th className="py-1 text-right font-medium">Maior dia</th></tr>
              </thead>
              <tbody className="divide-y divide-border tabular-nums">
                <tr>
                  <td className="py-1 pr-3">Baixas por dia</td>
                  <td className="py-1 pr-3 text-right">{stats.averageCount}</td>
                  <td className="py-1 pr-3 text-right">{stats.p95Count}</td>
                  <td className="py-1 text-right">{stats.maxCount}</td>
                </tr>
                {view.valuesHidden ? null : (
                  <tr>
                    <td className="py-1 pr-3">Valor por dia</td>
                    <td className="py-1 pr-3 text-right">{stats.averageAmount != null ? formatMoney(stats.averageAmount) : '—'}</td>
                    <td className="py-1 pr-3 text-right">{stats.p95Amount != null ? formatMoney(stats.p95Amount) : '—'}</td>
                    <td className="py-1 text-right">{stats.maxAmount != null ? formatMoney(stats.maxAmount) : '—'}</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
          <p className="mt-2 text-sm tabular-nums text-muted-foreground">Contados {stats.days} dias, inclusive os sem baixa.</p>
          {view.suggestion ? (
            <p className="mt-1 text-sm tabular-nums">
              Sugestão (cerca de 2 × p95): {view.suggestion.dailyCount} baixas por dia
              {view.suggestion.dailyAmount != null ? `, ${formatMoney(view.suggestion.dailyAmount)} por dia` : ''}
              {view.suggestion.singleAmount != null ? ` e até ${formatMoney(view.suggestion.singleAmount)} por baixa` : ''}.
            </p>
          ) : null}
        </>
      )}
    </section>
  )
}
