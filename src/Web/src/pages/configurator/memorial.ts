import type { ConfigurationLineView, ConfigurationRow, ConfigurationView, QuestionDoc } from '@/api/generated/model'
import { QuestionKind } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'
import { type AnswerDraft, formatQuantity, initialAnswers, toField } from './simulation'

/** Caminhos do memorial de cálculo (CFG-03a). */
export const memorialsPath = '/app/configurador/memoriais'
export const memorialPath = (id: string) => `${memorialsPath}/${id}`

/** Abas da lista (CA 34): o padrão é "A validar". */
export const MEMORIAL_TABS = [
  { value: 'a-validar', api: 'to_validate', label: 'A validar' },
  { value: 'validados', api: 'validated', label: 'Validados' },
  { value: 'todos', api: 'all', label: 'Todos' },
] as const

export const tabOf = (value: string | undefined) => MEMORIAL_TABS.find((t) => t.value === value) ?? MEMORIAL_TABS[0]

/** Teto de linhas da BOM da OS: acima dele a validação avisa (a OS não leva tudo). */
export const BOM_MAX_LINES = 200

/** Situação do memorial no cabeçalho e na lista. */
export function statusChip(m: Pick<ConfigurationView, 'status' | 'validatedByName'> | Pick<ConfigurationRow, 'status' | 'validatedByName'>): { label: string; tone: StatusTone } {
  switch (m.status) {
    case 'Validated': return { label: m.validatedByName ? `Validado por ${m.validatedByName}` : 'Validado', tone: 'ok' }
    case 'Superseded': return { label: 'Substituído', tone: 'neutral' }
    case 'Cancelled': return { label: 'Cancelado', tone: 'neutral' }
    default: return { label: 'Sugestão a validar', tone: 'warn' }
  }
}

/** Chips de estado (CA 34): pendência, valor a validar, regras desatualizadas e bloqueio. */
export function memorialChips(m: Pick<ConfigurationRow, 'hasPending' | 'usesUnvalidated' | 'rulesOutdated' | 'blocked'>): { label: string; tone: StatusTone }[] {
  const chips: { label: string; tone: StatusTone }[] = []
  if (m.blocked) chips.push({ label: 'Não pode seguir', tone: 'crit' })
  if (m.rulesOutdated) chips.push({ label: 'Regras desatualizadas', tone: 'warn' })
  if (m.hasPending) chips.push({ label: 'Com pendência', tone: 'warn' })
  if (m.usesUnvalidated) chips.push({ label: 'Usa valor a validar', tone: 'info' })
  return chips
}

const PENDING_LABEL: Record<string, string> = { Consult: 'Fora das regras', ToDefine: 'Valor não cadastrado' }

/** O que o motor deu e o que ficou: "Calculado 12 → Ajustado 14", com o item quando mudou (CA 17). */
export function adjustmentText(line: Pick<ConfigurationLineView, 'isAdjusted' | 'isRemoved' | 'source' | 'originalQuantity' | 'originalPending' | 'originalItem' | 'item' | 'quantity'>): string | null {
  if (!line.isAdjusted) return null
  if (line.source === 'Manual') return 'Incluída à mão'
  const before = line.originalPending && line.originalPending !== 'None' ? PENDING_LABEL[line.originalPending] ?? 'Pendente' : formatQuantity(line.originalQuantity)
  const itemChanged = !!line.originalItem && !!line.item && line.originalItem.id !== line.item.id
  if (line.isRemoved) return `Calculado ${before} → Excluída`
  return `Calculado ${before}${itemChanged ? ` (${line.originalItem!.code})` : ''} → Ajustado ${formatQuantity(line.quantity)}${itemChanged ? ` (${line.item!.code})` : ''}`
}

export const pendingLabel = (pending: string | null | undefined) => (pending && pending !== 'None' ? PENDING_LABEL[pending] ?? 'Pendente' : null)

/** Linhas agrupadas pelo grupo, na ordem da sequência. */
export function groupLines(lines: readonly ConfigurationLineView[]): [string, ConfigurationLineView[]][] {
  const map = new Map<string, ConfigurationLineView[]>()
  for (const line of [...lines].sort((a, b) => a.sequence - b.sequence)) map.set(line.group ?? '', [...(map.get(line.group ?? '') ?? []), line])
  return [...map.entries()]
}

/** O problema que leva o foco quando a validação é recusada (CA 26): a linha, o produto ou o topo. */
export function firstProblemTarget(issues: readonly { kind: string; lineId?: string | null }[]): string {
  const first = issues[0]
  if (!first) return 'memorial-topo'
  if (first.kind === 'line' && first.lineId) return `linha-${first.lineId}`
  if (first.kind === 'product') return 'memorial-produto'
  if (first.kind === 'blocked') return 'memorial-verificacoes'
  return 'memorial-topo'
}

/**
 * Respostas iniciais do memorial (S-7): as do Comercial vêm com o valor inicial; as da Engenharia ficam vazias para o cálculo marcar "Estimado" quando
 * ninguém informar (o servidor completa com o valor inicial vigente).
 */
export function memorialAnswers(questions: readonly QuestionDoc[]): AnswerDraft {
  const answers = initialAnswers(questions)
  for (const q of questions) if (q.answeredBy === 'Engineering') answers[q.key] = ''
  return answers
}

/** Respostas gravadas no memorial, de volta para os campos (número com vírgula); as estimadas ficam vazias. */
export function answersFromMemorial(questions: readonly QuestionDoc[], view: Pick<ConfigurationView, 'answers' | 'estimatedKeys'>): AnswerDraft {
  const answers: AnswerDraft = Object.fromEntries(questions.map((q) => [q.key, '']))
  const estimated = new Set(view.estimatedKeys)
  for (const a of view.answers) {
    const q = questions.find((x) => x.key === a.key)
    if (q && !estimated.has(a.key)) answers[a.key] = q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal ? toField(a.raw) : a.raw
  }
  return answers
}

/** Leva o foco ao primeiro problema (CA 26): a linha, o produto, as verificações ou o topo do memorial. */
export function focusProblem(issues: readonly { kind: string; lineId?: string | null }[]) {
  window.setTimeout(() => {
    const target = document.getElementById(firstProblemTarget(issues))
    target?.scrollIntoView({ block: 'center' })
    target?.focus()
  }, 0)
}

/**
 * Próximo passo depois de pedir a validação (CFG-03c CA 8): o memorial de orçamento leva de volta ao orçamento; o resto fica onde está.
 * Sem rota própria: a tela volta pelo histórico, de onde a pessoa veio (o item do orçamento).
 */
export function requestNextStep(view: Pick<ConfigurationView, 'origin' | 'validationRequestedAt'>): { label: string } | null {
  return view.origin === 'Quote' && view.validationRequestedAt ? { label: 'Voltar ao orçamento' } : null
}
