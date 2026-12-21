import type { CashSessionDetail, CashSessionEndRequest } from '@/api/generated/model'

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
