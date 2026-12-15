import { useEffect, useId, useMemo, useRef, useState } from 'react'
import type { AnalysisView } from '@/api/generated/model'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { CONFIGURATOR_DICAS } from '../dicas'
import { input } from '../fields'
import { type FormulaServices, useRuleContext } from '../rule-context'
import { KIND_LABEL, type Suggestion, applySuggestion, functionAt, suggest, typeLabel } from './suggest'

const PAUSE_MS = 350

/** Resultado da análise junto do texto que ela conferiu (só vale se o texto ainda for o mesmo). */
interface Analysis {
  text: string
  view: AnalysisView | null
  failed: boolean
}

/**
 * Editor da fórmula livre (CFG-02d CA 1 a 3 e 6): campo de texto com sugestões de nomes e funções (caixa de combinação acessível), o erro do servidor
 * sublinhado na posição e dito por extenso (também anunciado para leitor de tela), o tipo do resultado e a assinatura da função onde o cursor está. É um
 * componente próprio, sem biblioteca de editor: não executa código nenhum e o texto só vai ao servidor para ser analisado.
 */
export function FormulaEditor({ value, onChange, label, expected, variableId, services, ...aria }: {
  value: string
  onChange: (value: string) => void
  label: string
  /** O tipo que o lugar exige (`Number`, `Logical`, `Item`), para o servidor conferir. */
  expected?: string
  /** O cálculo que está sendo editado: a análise troca a fórmula gravada dele pelo texto. */
  variableId?: string
  services: FormulaServices
  id?: string
  'aria-invalid'?: boolean
  'aria-describedby'?: string
}) {
  const ctx = useRuleContext()
  const uid = useId()
  const listId = `${uid}-list`
  const statusId = `${uid}-status`
  const areaRef = useRef<HTMLTextAreaElement>(null)
  const mirrorRef = useRef<HTMLDivElement>(null)
  const [caret, setCaret] = useState(value.length)
  const [open, setOpen] = useState(false)
  const [forced, setForced] = useState(false)
  const [active, setActive] = useState(0)
  const [focused, setFocused] = useState(false)
  const [analysis, setAnalysis] = useState<Analysis | null>(null)
  const readOnly = ctx.readOnly

  useEffect(() => {
    if (readOnly || value.trim() === '') return
    let live = true
    const timer = window.setTimeout(() => {
      services.analyze(value, expected, variableId).then(
        (view) => { if (live) setAnalysis({ text: value, view, failed: false }) },
        () => { if (live) setAnalysis({ text: value, view: null, failed: true }) },
      )
    }, PAUSE_MS)
    return () => { live = false; window.clearTimeout(timer) }
  }, [value, expected, variableId, readOnly, services])

  const result = useMemo(
    () => (open && !readOnly ? suggest({ text: value, caret, scope: ctx.scope, tables: ctx.tables, functions: services.functions, force: forced }) : null),
    [open, readOnly, value, caret, ctx.scope, ctx.tables, services.functions, forced],
  )
  const items = result?.items ?? []
  const listOpen = open && items.length > 0
  const current = analysis && analysis.text === value ? analysis : null
  const view = current?.view ?? null
  const error = view && !view.isValid ? view.errors[0] : null
  const fn = focused ? functionAt(value, caret, services.functions) : undefined

  const accept = (suggestion: Suggestion) => {
    if (!result) return
    const next = applySuggestion(value, result, suggestion)
    onChange(next.text)
    setOpen(false)
    setForced(false)
    window.requestAnimationFrame(() => {
      areaRef.current?.focus()
      areaRef.current?.setSelectionRange(next.caret, next.caret)
      setCaret(next.caret)
    })
  }

  const onKeyDown = (event: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key === ' ' && event.ctrlKey) {
      event.preventDefault()
      setForced(true)
      setOpen(true)
      setActive(0)
      return
    }
    if (!listOpen) return
    if (event.key === 'ArrowDown') { event.preventDefault(); setActive((i) => (i + 1) % items.length) }
    else if (event.key === 'ArrowUp') { event.preventDefault(); setActive((i) => (i - 1 + items.length) % items.length) }
    else if (event.key === 'Enter') { event.preventDefault(); accept(items[Math.min(active, items.length - 1)]) }
    else if (event.key === 'Escape') { event.preventDefault(); setOpen(false); setForced(false) }
    // Tab não aceita: segue o foco como em qualquer campo (CA 6).
  }

  const segments = useMemo(() => {
    if (!error) return null
    const start = Math.max(0, Math.min(error.start, value.length))
    const end = Math.max(start + 1, Math.min(error.end, value.length))
    return [value.slice(0, start), value.slice(start, end), value.slice(end)] as const
  }, [error, value])

  const rows = Math.min(10, Math.max(3, value.split('\n').length + Math.floor(value.length / 70)))
  const shownType = view?.isValid && view.resultType && view.resultType !== 'Any' ? `Resulta em ${typeLabel(view.resultType)}${view.unit ? `, em ${view.unit}` : ''}` : null
  const describedBy = [aria['aria-describedby'], statusId].filter(Boolean).join(' ')

  return (
    <div className="space-y-1">
      <div className="relative">
        <div ref={mirrorRef} aria-hidden="true" className={cn(input, 'pointer-events-none absolute inset-0 overflow-hidden whitespace-pre-wrap break-words font-mono text-transparent')}>
          {segments ? <>{segments[0]}<span className="underline decoration-crit-ink decoration-wavy underline-offset-4">{segments[1]}</span>{segments[2]}</> : value}
          {'​'}
        </div>
        <textarea
          ref={areaRef} id={aria.id} role="combobox" aria-label={label} aria-autocomplete="list" aria-haspopup="listbox" aria-expanded={listOpen} aria-controls={listId}
          aria-activedescendant={listOpen ? `${uid}-opt-${Math.min(active, items.length - 1)}` : undefined} aria-invalid={!!error || aria['aria-invalid']} aria-describedby={describedBy}
          disabled={readOnly} rows={rows} maxLength={1000} spellCheck={false} value={value}
          className={cn(input, 'relative block resize-y bg-transparent font-mono')}
          onChange={(e) => { onChange(e.target.value); setCaret(e.target.selectionStart); setOpen(true); setForced(false); setActive(0) }}
          onSelect={(e) => setCaret(e.currentTarget.selectionStart)}
          onKeyDown={onKeyDown}
          onScroll={(e) => { if (mirrorRef.current) mirrorRef.current.scrollTop = e.currentTarget.scrollTop }}
          onFocus={() => setFocused(true)}
          onBlur={() => { setFocused(false); setOpen(false); setForced(false) }} />
        <ul id={listId} role="listbox" aria-label={`Sugestões para ${label}`} hidden={!listOpen}
          className="absolute left-0 right-0 top-full z-30 mt-1 max-h-60 overflow-y-auto rounded-md border border-border bg-popover p-1 text-sm text-popover-foreground shadow-lg">
          {items.map((s, i) => (
            <li key={s.id} id={`${uid}-opt-${i}`} role="option" aria-selected={i === Math.min(active, items.length - 1)}
              className={cn('flex cursor-pointer items-baseline justify-between gap-3 rounded-sm px-2 py-1', i === Math.min(active, items.length - 1) && 'bg-muted')}
              onMouseDown={(e) => e.preventDefault()} onClick={() => accept(s)} onMouseEnter={() => setActive(i)}>
              <span className="min-w-0"><span className={cn('font-medium', s.kind === 'function' && 'font-mono')}>{s.label}</span>{s.kind !== 'function' && s.detail ? <span className="ml-2 font-mono text-xs text-muted-foreground">{s.detail}</span> : null}</span>
              <span className="shrink-0 text-xs text-muted-foreground">{KIND_LABEL[s.kind]}{s.type ? ` · ${s.type}` : ''}{s.unit ? ` · ${s.unit}` : ''}</span>
            </li>
          ))}
        </ul>
      </div>
      <div id={statusId} className="min-h-4 text-xs">
        {error ? <p role="alert" className="text-crit-ink">{`Coluna ${error.start + 1}: ${error.message}`}</p>
          : current?.failed ? <p className="text-muted-foreground">Não foi possível conferir agora. Ao salvar, o servidor confere de novo.</p>
          : shownType ? <p aria-live="polite" className="text-muted-foreground">{shownType}</p> : null}
      </div>
      {fn ? (
        <div role="note" className="rounded-md border border-border bg-muted px-2 py-1 text-xs">
          <p className="font-mono font-semibold">{fn.signature}</p>
          <p>{fn.summary}</p>
          <p className="text-muted-foreground">Exemplo: <code className="font-mono">{fn.example}</code></p>
        </div>
      ) : null}
      {!readOnly ? <p className="text-xs text-muted-foreground">Digite para ver sugestões; Ctrl+Espaço mostra todas.<Dica nome="Fórmula livre" texto={CONFIGURATOR_DICAS.editorFormula} /></p> : null}
    </div>
  )
}
