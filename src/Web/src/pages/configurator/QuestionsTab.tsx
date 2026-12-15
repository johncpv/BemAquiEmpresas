import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core'
import { SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { ArrowDown, ArrowUp, ChevronDown, ChevronRight, GripVertical, Plus, Trash2 } from 'lucide-react'
import { useState } from 'react'
import type { OptionDoc, QuestionDoc } from '@/api/generated/model'
import { AnsweredBy, QuestionKind } from '@/api/generated/model'
import { EmptyState } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'
import { LIMITS, QUESTION_KIND_LABEL, carry, hasForbiddenChars, newQuestion, suggestKey, uidOf, uniqueKey } from './configurator'
import { Field, NumberInput, btn, btnPrimary, input } from './fields'
import { UsedInButton } from './UsedIn'

interface Props {
  questions: QuestionDoc[]
  onChange: (questions: QuestionDoc[]) => void
  readOnly: boolean
  /** Erros do servidor (422) por campo, no formato `[0].key`. */
  errors: Record<string, string>
  /** Chaves já usadas por constantes, para a sugestão não repetir. */
  otherKeys: readonly string[]
  /** Chaves e tipos das perguntas da revisão liberada: travados na revisão seguinte (CA 16). */
  lockedIds: ReadonlySet<string>
  /** Pergunta aberta (a recém-criada abre sozinha). */
  openUid: string | null
  onOpen: (uid: string | null) => void
}

/**
 * Aba Perguntas (CA 11 a 16): lista ordenável por arraste ou pelos botões "Mover para cima/baixo", agrupada pelo grupo (cabeçalho a cada troca),
 * com o formulário da pergunta aberto no próprio lugar. "Muda o que foi vendido" aparece desde a CFG-04b; "Conferir na Qualidade" segue oculto (E-7).
 */
export function QuestionsTab({ questions, onChange, readOnly, errors, otherKeys, lockedIds, openUid, onOpen }: Props) {
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }))
  const uids = questions.map((q) => uidOf(q))
  const update = (index: number, patch: Partial<QuestionDoc>) => onChange(questions.map((q, i) => (i === index ? carry(q, { ...q, ...patch }) : q)))
  const move = (index: number, delta: number) => {
    const to = index + delta
    if (to >= 0 && to < questions.length) onChange(arrayMove(questions, index, to))
  }
  const onDragEnd = (event: DragEndEvent) => {
    if (!event.over || event.active.id === event.over.id) return
    onChange(arrayMove(questions, uids.indexOf(String(event.active.id)), uids.indexOf(String(event.over.id))))
  }
  const add = () => {
    const created = newQuestion(questions.at(-1)?.groupName ?? null)
    onChange([...questions, created])
    onOpen(uidOf(created))
  }
  const remove = (index: number) => onChange(questions.filter((_, i) => i !== index))
  const groups = [...new Set(questions.map((q) => q.groupName).filter((g): g is string => !!g))]

  if (questions.length === 0) {
    return (
      <EmptyState title="Nenhuma pergunta ainda."
        description="As perguntas são o que alguém informa em cada obra: medidas, opções, tipo de uso. Comece pela primeira."
        action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={add}>Adicionar a primeira pergunta</button>} />
    )
  }
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-semibold">Perguntas<Dica nome="Pergunta" texto={CONFIGURATOR_DICAS.pergunta} /></h2>
        {readOnly ? null : (
          <button type="button" className={btnPrimary} onClick={add} disabled={questions.length >= LIMITS.questions}>
            <Plus aria-hidden="true" className="mr-1 inline size-4" />Nova pergunta
          </button>
        )}
      </div>
      <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
        <SortableContext items={uids} strategy={verticalListSortingStrategy}>
          <ol aria-label="Perguntas do configurador" className="space-y-2">
            {questions.map((q, i) => (
              <QuestionItem key={uids[i]} uid={uids[i]} question={q} index={i} count={questions.length} readOnly={readOnly} open={openUid === uids[i]}
                groupHeader={(q.groupName ?? '') !== (questions[i - 1]?.groupName ?? '') || i === 0 ? (q.groupName || 'Sem grupo') : null}
                onToggle={() => onOpen(openUid === uids[i] ? null : uids[i])} errors={errors} groups={groups}
                locked={!!q.id && lockedIds.has(q.id)} onMove={(d) => move(i, d)} onRemove={() => remove(i)}
                onChange={(patch) => update(i, patch)} takenKeys={[...questions.filter((_, k) => k !== i).map((x) => x.key), ...otherKeys]} />
            ))}
          </ol>
        </SortableContext>
      </DndContext>
    </div>
  )
}

function QuestionItem({ uid, question: q, index, count, readOnly, open, groupHeader, onToggle, errors, groups, locked, onMove, onRemove, onChange, takenKeys }: {
  uid: string
  question: QuestionDoc
  index: number
  count: number
  readOnly: boolean
  open: boolean
  groupHeader: string | null
  onToggle: () => void
  errors: Record<string, string>
  groups: string[]
  locked: boolean
  onMove: (delta: number) => void
  onRemove: () => void
  onChange: (patch: Partial<QuestionDoc>) => void
  takenKeys: string[]
}) {
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: uid, disabled: readOnly })
  const err = (field: string) => errors[`[${index}].${field}`]
  const itemError = errors[`[${index}]`]
  const hasError = Object.keys(errors).some((k) => k === `[${index}]` || k.startsWith(`[${index}].`))
  const numeric = q.kind === QuestionKind.Integer || q.kind === QuestionKind.Decimal
  const [keyTouched, setKeyTouched] = useState(!!q.id || q.key !== '')
  const setLabel = (label: string) => onChange(keyTouched ? { label } : { label, key: uniqueKey(suggestKey(label), takenKeys) })
  const options = q.options ?? []
  const setOption = (i: number, patch: Partial<OptionDoc>) => onChange({ options: options.map((o, k) => (k === i ? { ...o, ...patch } : o)) })
  const optionBad = (o: OptionDoc) => hasForbiddenChars(o.value) || hasForbiddenChars(o.label)

  return (
    <li ref={setNodeRef} style={{ transform: CSS.Transform.toString(transform), transition }} className={isDragging ? 'relative z-10 opacity-80' : undefined}>
      {groupHeader !== null ? <p className="mb-1 mt-2 text-xs font-semibold uppercase tracking-wide text-muted-foreground">{groupHeader}</p> : null}
      <div className={`rounded-md border bg-card ${hasError ? 'border-crit' : 'border-border'}`}>
        <div className="flex flex-wrap items-center gap-2 px-2 py-2">
          {readOnly ? null : (
            <button type="button" aria-label={`Arrastar a pergunta ${q.label || index + 1}`} className="cursor-grab rounded p-1 text-muted-foreground" {...attributes} {...listeners}>
              <GripVertical aria-hidden="true" className="size-4" />
            </button>
          )}
          <button type="button" onClick={onToggle} aria-expanded={open} className="flex min-w-0 flex-1 items-center gap-2 text-left text-sm">
            {open ? <ChevronDown aria-hidden="true" className="size-4 shrink-0" /> : <ChevronRight aria-hidden="true" className="size-4 shrink-0" />}
            <span className="min-w-0 truncate font-semibold">{q.label || 'Pergunta sem rótulo'}</span>
            <span className="shrink-0 text-xs text-muted-foreground">{QUESTION_KIND_LABEL[q.kind]}{q.unitLabel ? ` · ${q.unitLabel}` : ''}</span>
          </button>
          <span className="flex flex-wrap gap-1">
            {q.isRequired ? <StatusChip tone="neutral">Obrigatória</StatusChip> : <StatusChip tone="neutral">Opcional</StatusChip>}
            <StatusChip tone="info">{q.answeredBy === AnsweredBy.Sales ? 'Comercial' : 'Engenharia'}</StatusChip>
            {hasError ? <StatusChip tone="crit">Corrigir</StatusChip> : null}
          </span>
          <UsedInButton id={q.id} label={q.label} />
          {readOnly ? null : (
            <span className="flex gap-1">
              <button type="button" aria-label={`Mover para cima: ${q.label || index + 1}`} className={btn} disabled={index === 0} onClick={() => onMove(-1)}><ArrowUp aria-hidden="true" className="size-4" /></button>
              <button type="button" aria-label={`Mover para baixo: ${q.label || index + 1}`} className={btn} disabled={index === count - 1} onClick={() => onMove(1)}><ArrowDown aria-hidden="true" className="size-4" /></button>
            </span>
          )}
        </div>
        {itemError ? <p role="alert" className="px-3 pb-2 text-xs text-crit-ink">{itemError}</p> : null}
        {open ? (
          <fieldset disabled={readOnly} className="grid gap-3 border-t border-border p-3 sm:grid-cols-2">
            <legend className="sr-only">Pergunta {q.label || index + 1}</legend>
            <Field label="Rótulo" error={err('label')} className="sm:col-span-2">
              {(p) => <input {...p} value={q.label} maxLength={80} onChange={(e) => setLabel(e.target.value)} className={input} />}
            </Field>
            <Field label="Tipo" error={err('kind')} hint={locked ? 'Travado: a pergunta existe na revisão liberada.' : undefined}>
              {(p) => (
                <select {...p} value={q.kind} disabled={locked} className={input}
                  onChange={(e) => onChange({ kind: e.target.value as QuestionDoc['kind'], options: e.target.value === QuestionKind.Option ? options : null, defaultValue: null })}>
                  {Object.values(QuestionKind).map((k) => <option key={k} value={k}>{QUESTION_KIND_LABEL[k]}</option>)}
                </select>
              )}
            </Field>
            <Field label="Unidade" error={err('unitLabel')}>
              {(p) => <input {...p} value={q.unitLabel ?? ''} maxLength={12} placeholder="mm, m, kg" onChange={(e) => onChange({ unitLabel: e.target.value || null })} className={input} />}
            </Field>
            {numeric ? (
              <>
                <Field label="Mínimo" error={err('min')}>{(p) => <NumberInput {...p} value={q.min} onChange={(min) => onChange({ min })} />}</Field>
                <Field label="Máximo" error={err('max')}>{(p) => <NumberInput {...p} value={q.max} onChange={(max) => onChange({ max })} />}</Field>
              </>
            ) : null}
            <Field label="Valor inicial" error={err('defaultValue')} hint={q.kind === QuestionKind.Option && options.length === 0 ? 'Adicione as opções abaixo e depois escolha aqui a que já vem marcada.' : 'Já vem preenchido na obra; quem responde só muda se precisar.'}>
              {(p) => q.kind === QuestionKind.Boolean ? (
                <select {...p} value={q.defaultValue ?? ''} className={input} onChange={(e) => onChange({ defaultValue: e.target.value || null })}>
                  <option value="">Sem valor inicial</option><option value="true">Sim</option><option value="false">Não</option>
                </select>
              ) : q.kind === QuestionKind.Option ? (
                <select {...p} value={q.defaultValue ?? ''} className={input} onChange={(e) => onChange({ defaultValue: e.target.value || null })}>
                  <option value="">Sem valor inicial</option>{options.filter((o) => o.value !== '').map((o) => <option key={o.value} value={o.value}>{o.label || o.value}</option>)}
                </select>
              ) : (
                <NumberInput {...p} value={q.defaultValue === null || q.defaultValue === '' ? null : Number(q.defaultValue)} onChange={(v) => onChange({ defaultValue: v === null ? null : String(v) })} />
              )}
            </Field>
            <Field label="Grupo" error={err('groupName')}>
              {(p) => (
                <>
                  <input {...p} value={q.groupName ?? ''} maxLength={40} list={`grupos-${uid}`} onChange={(e) => onChange({ groupName: e.target.value || null })} className={input} />
                  <datalist id={`grupos-${uid}`}>{groups.map((g) => <option key={g} value={g} />)}</datalist>
                </>
              )}
            </Field>
            <Field label="Quem responde" error={err('answeredBy')}>
              {(p) => (
                <select {...p} value={q.answeredBy} className={input} onChange={(e) => onChange({ answeredBy: e.target.value as QuestionDoc['answeredBy'] })}>
                  <option value={AnsweredBy.Sales}>Comercial</option><option value={AnsweredBy.Engineering}>Engenharia</option>
                </select>
              )}
            </Field>
            <div className="flex flex-wrap items-center gap-4 text-sm sm:col-span-2">
              <label className="inline-flex items-center gap-2"><input type="checkbox" checked={q.isRequired} onChange={(e) => onChange({ isRequired: e.target.checked })} />Obrigatória</label>
              <label className="inline-flex items-center gap-2"><input type="checkbox" checked={q.inSpecification} onChange={(e) => onChange({ inSpecification: e.target.checked })} />Aparece na especificação</label>
              <label className="inline-flex items-center gap-2"><input type="checkbox" checked={q.checkOnQuality} onChange={(e) => onChange({ checkOnQuality: e.target.checked })} />Conferir na Qualidade<Dica nome="Conferir na Qualidade" texto={CONFIGURATOR_DICAS.conferirQualidade} /></label>
              <span className="inline-flex items-center"><label className="inline-flex items-center gap-2"><input type="checkbox" checked={q.isCommercial} onChange={(e) => onChange({ isCommercial: e.target.checked })} />Muda o que foi vendido</label><Dica nome="Muda o que foi vendido" texto={CONFIGURATOR_DICAS.mudaVendido} /></span>
            </div>
            <Field label="Texto de ajuda" error={err('helpText')} hint="Aparece para quem responde, embaixo da pergunta. Diga o que medir ou escolher e de onde vem o dado." className="sm:col-span-2">
              {(p) => <input {...p} value={q.helpText ?? ''} maxLength={200} placeholder="Ex.: Distância entre o piso da primeira e o da última parada, em metros." onChange={(e) => onChange({ helpText: e.target.value || null })} className={input} />}
            </Field>
            {q.kind === QuestionKind.Option ? (
              <div className="space-y-2 sm:col-span-2">
                <p className="text-sm font-medium">Opções ({options.length} de {LIMITS.options})</p>
                <p className="text-xs text-muted-foreground">O valor é o código curto usado nas regras (minúsculas, sem espaço); o texto é o que o vendedor vê.</p>
                {options.length > 0 ? (
                  <div aria-hidden="true" className="grid grid-cols-[1fr_1fr_auto] gap-2 text-xs font-medium text-muted-foreground">
                    <span>Valor</span><span>Texto que aparece</span><span className="w-9" />
                  </div>
                ) : null}
                {err('options') ? <p role="alert" className="text-xs text-crit-ink">{err('options')}</p> : null}
                {options.map((o, k) => (
                  <div key={k} className="grid grid-cols-[1fr_1fr_auto] items-start gap-2">
                    <input aria-label={`Valor da opção ${k + 1}`} placeholder="ex.: inox" value={o.value} maxLength={40} aria-invalid={optionBad(o) || !!errors[`[${index}].options[${k}].value`]} onChange={(e) => setOption(k, { value: e.target.value })} className={input} />
                    <input aria-label={`Rótulo da opção ${k + 1}`} placeholder="ex.: Inox escovado" value={o.label} maxLength={80} aria-invalid={!!errors[`[${index}].options[${k}].label`]} onChange={(e) => setOption(k, { label: e.target.value })} className={input} />
                    <button type="button" aria-label={`Remover a opção ${k + 1}`} className={btn} onClick={() => onChange({ options: options.filter((_, n) => n !== k) })}><Trash2 aria-hidden="true" className="size-4" /></button>
                    {errors[`[${index}].options[${k}].value`] ? <p role="alert" className="col-span-3 text-xs text-crit-ink">{errors[`[${index}].options[${k}].value`]}</p> : null}
                  </div>
                ))}
                <button type="button" className={btn} disabled={options.length >= LIMITS.options} onClick={() => onChange({ options: [...options, { value: '', label: '' }] })}>Adicionar opção</button>
              </div>
            ) : null}
            <details className="text-sm sm:col-span-2">
              <summary className="cursor-pointer font-medium">Avançado</summary>
              <div className="mt-2 max-w-xs">
                <Field label="Chave (nome usado nas fórmulas)" error={err('key')} hint={locked ? 'Travada: a pergunta existe na revisão liberada.' : 'Gerada sozinha a partir do rótulo; só mude se precisar. Minúsculas, dígitos e _, até 40 caracteres.'}>
                  {(p) => <input {...p} value={q.key} maxLength={40} disabled={locked} onChange={(e) => { setKeyTouched(true); onChange({ key: e.target.value }) }} className={input} />}
                </Field>
              </div>
            </details>
            {readOnly ? null : (
              <div className="sm:col-span-2">
                <button type="button" className={btn} onClick={onRemove}><Trash2 aria-hidden="true" className="mr-1 inline size-4" />Excluir pergunta</button>
              </div>
            )}
          </fieldset>
        ) : null}
      </div>
    </li>
  )
}
