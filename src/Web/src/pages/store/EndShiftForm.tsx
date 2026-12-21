import { useState } from 'react'
import type { CashSessionDetail, CashSessionEndRequest } from '@/api/generated/model'
import { Field, FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput } from '@/components/form/inputs'

export const END_TITLE = 'Encerrar o turno deste caixa?'
export const WITHOUT_COUNT_HINT = 'Sem contagem, o contado entra zerado e o turno vai para a conferência: a diferença aparece inteira como falta até alguém conferir e aprovar.'

/** O pedido de "Encerrar turno": com a contagem por forma e o fundo que fica, ou sem contagem. Devolve o texto do problema quando falta algo. */
export function endRequest(detail: Pick<CashSessionDetail, 'version' | 'countMethods'>, form: { reason: string; withoutCount: boolean; counted: Record<string, string | null>; kept: string | null }):
  { ok: true; body: CashSessionEndRequest } | { ok: false; message: string } {
  const reason = form.reason.trim()
  if (reason.length < 3) return { ok: false, message: 'Informe o motivo.' }
  if (form.withoutCount) return { ok: true, body: { reason, version: detail.version, withoutCount: true } }
  const methods = countLines(detail)
  const lines = methods.map((m) => ({ paymentMethodId: m.id, counted: Number(form.counted[m.key] ?? '0') }))
  const cash = methods.reduce((sum, m, i) => (m.cash ? sum + lines[i].counted : sum), 0)
  const kept = Number(form.kept ?? '0')
  if (kept > cash) return { ok: false, message: 'O fundo que fica não pode passar do dinheiro contado.' }
  return { ok: true, body: { reason, version: detail.version, withoutCount: false, keptAmount: kept, lines } }
}

/** As formas da contagem: as da loja; sem forma Dinheiro cadastrada, entra a linha "Dinheiro" sem forma. */
export function countLines(detail: Pick<CashSessionDetail, 'countMethods'>): { key: string; id: string | null; name: string; cash: boolean }[] {
  const methods = (detail.countMethods ?? []).map((m) => ({ key: m.id, id: m.id as string | null, name: m.name, cash: m.type === 'Cash' }))
  return methods.some((m) => m.cash) ? methods : [{ key: 'dinheiro', id: null, name: 'Dinheiro', cash: true }, ...methods]
}

/**
 * "Encerrar turno" na retaguarda (PDV-18, ADR 0065): quem aprova vendas encerra o turno aberto de outro operador, com o motivo e a contagem (o
 * dinheiro da gaveta e os comprovantes de cada forma), ou sem contagem. O Proprietário é avisado e o encerramento fica no histórico do caixa.
 */
export function EndShiftForm({ detail, busy, error, onCancel, onSubmit }: {
  detail: CashSessionDetail
  busy: boolean
  error: string | null
  onCancel: () => void
  onSubmit: (body: CashSessionEndRequest) => void
}) {
  const [reason, setReason] = useState('')
  const [withoutCount, setWithoutCount] = useState(false)
  const [counted, setCounted] = useState<Record<string, string | null>>({})
  const [kept, setKept] = useState<string | null>(String(detail.openingAmount))
  const [problem, setProblem] = useState<string | null>(null)
  const lines = countLines(detail)

  const submit = () => {
    const request = endRequest(detail, { reason, withoutCount, counted, kept })
    if (!request.ok) { setProblem(request.message); return }
    setProblem(null)
    onSubmit(request.body)
  }

  return (
    <div className="space-y-3 rounded-md border border-border p-3">
      <p className="text-sm font-semibold">{END_TITLE}</p>
      <p className="text-sm text-muted-foreground">
        Use quando {detail.operatorName} foi embora sem fechar ou o aparelho do caixa foi trocado. O turno fecha com a sua contagem, o Proprietário é avisado e o próximo operador abre o caixa normalmente. Venda que ainda chegar deste turno vai para as Pendências do PDV.
      </p>
      <Field label="Motivo" required>
        {(p) => <textarea {...p} value={reason} maxLength={300} rows={2} onChange={(e) => setReason(e.target.value)} className={inputClass} />}
      </Field>
      <label className="flex items-start gap-2 text-sm">
        <input type="checkbox" checked={withoutCount} onChange={(e) => setWithoutCount(e.target.checked)} className="mt-1" />
        <span><span className="font-semibold">Sem contagem</span><span className="block text-muted-foreground">{WITHOUT_COUNT_HINT}</span></span>
      </label>
      {withoutCount ? null : (
        <fieldset className="space-y-2">
          <legend className="text-sm font-semibold">Contagem da gaveta e dos comprovantes</legend>
          <div className="grid gap-2 sm:grid-cols-2">
            {lines.map((m) => (
              <Field key={m.key} label={m.cash ? `${m.name} na gaveta` : `Comprovantes de ${m.name}`}>
                {(p) => <MoneyInput {...p} value={counted[m.key] ?? null} onChange={(v) => setCounted({ ...counted, [m.key]: v })} />}
              </Field>
            ))}
            <Field label="Fundo que fica na gaveta" dica="O dinheiro que fica na gaveta para o troco do próximo turno. O resto do dinheiro contado vai para o cofre (recolhimento).">
              {(p) => <MoneyInput {...p} value={kept} onChange={setKept} />}
            </Field>
          </div>
        </fieldset>
      )}
      <FormError message={problem ?? error ?? undefined} />
      <div className="flex justify-end gap-2">
        <button type="button" onClick={onCancel} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Cancelar</button>
        <button type="button" disabled={busy} onClick={submit} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">
          {busy ? 'Encerrando…' : 'Encerrar turno'}
        </button>
      </div>
    </div>
  )
}
