import { useQuery } from '@tanstack/react-query'
import { Bold, Heading1, List, ListOrdered, Pilcrow } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import type { TermsFieldView, TermsPreview } from '@/api/generated/model'
import { Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { TermsBlocks } from './TermsBlocks'
import { applyTermsAction, insertField, TERMS_DICAS, type TermsAction, type TextEdit } from './terms-editor'

const TOOLS: { action: TermsAction; label: string; Icon: typeof Bold }[] = [
  { action: 'title', label: 'Título', Icon: Heading1 },
  { action: 'clause', label: 'Cláusula', Icon: Pilcrow },
  { action: 'bold', label: 'Negrito', Icon: Bold },
  { action: 'bullet', label: 'Lista', Icon: List },
  { action: 'numbered', label: 'Lista numerada', Icon: ListOrdered },
]

function useDebounced<T>(value: T, ms: number): T {
  const [current, setCurrent] = useState(value)
  useEffect(() => {
    const timer = setTimeout(() => setCurrent(value), ms)
    return () => clearTimeout(timer)
  }, [value, ms])
  return current
}

interface TermsEditorProps {
  id: string
  value: string
  onChange: (value: string) => void
  fields: readonly TermsFieldView[]
  /** Chave da prévia (tipo, documento) e a chamada que monta: em Configurações com exemplos, no documento com dados reais. */
  previewKey: readonly unknown[]
  preview: (text: string) => Promise<TermsPreview>
  previewLabel: string
}

/**
 * Editor dos termos (COM-10a CA 6, 7 e 10): barra com título, cláusula, negrito e listas; campos clicáveis; prévia montada pelo servidor
 * (com os mesmos analisador e validação de quem grava). Ao lado no desktop, embaixo no celular.
 */
export function TermsEditor({ id, value, onChange, fields, previewKey, preview, previewLabel }: TermsEditorProps) {
  const ref = useRef<HTMLTextAreaElement>(null)
  const debounced = useDebounced(value, 400)
  const result = useQuery({ queryKey: [...previewKey, debounced], queryFn: () => preview(debounced), enabled: debounced.trim().length > 0, staleTime: 30_000 })

  const apply = (edit: (text: string, start: number, end: number) => TextEdit) => {
    const el = ref.current
    const start = el?.selectionStart ?? value.length
    const end = el?.selectionEnd ?? value.length
    const next = edit(value, start, end)
    onChange(next.text)
    requestAnimationFrame(() => {
      el?.focus()
      el?.setSelectionRange(next.start, next.end)
    })
  }

  const issues = result.data?.issues ?? []
  const missing = result.data?.missingFields ?? []
  return (
    <div className="grid gap-4 lg:grid-cols-2">
      <div className="min-w-0 space-y-2">
        <div role="toolbar" aria-label="Formatação" className="flex gap-1 overflow-x-auto pb-1">
          {TOOLS.map(({ action, label, Icon }) => (
            <button key={action} type="button" onClick={() => apply((t, s, e) => applyTermsAction(t, s, e, action))}
              className="inline-flex min-h-11 shrink-0 items-center gap-1.5 rounded-md border border-border px-2.5 text-sm font-semibold hover:bg-muted">
              <Icon aria-hidden="true" className="size-4" />{label}
            </button>
          ))}
          <span className="self-center"><Dica nome="Cláusula" texto={TERMS_DICAS.clausula} /></span>
        </div>
        <label htmlFor={id} className="sr-only">Texto</label>
        <textarea id={id} ref={ref} value={value} onChange={(e) => onChange(e.target.value)} rows={16} maxLength={20000} spellCheck
          aria-invalid={issues.length > 0} aria-describedby={issues.length > 0 ? `${id}-issues` : undefined}
          className="w-full rounded-md border border-border bg-card px-3 py-2 font-mono text-sm" />
        <div>
          <p className="flex items-center text-xs font-semibold text-muted-foreground">Campos automáticos<Dica nome="Campos automáticos" texto={TERMS_DICAS.campos} /></p>
          <div className="mt-1 flex flex-wrap gap-1.5">
            {fields.map((f) => (
              <button key={f.code} type="button" title={f.label} onClick={() => apply((t, s, e) => insertField(t, s, e, f.code))}
                className="min-h-9 rounded-full border border-border bg-muted px-2.5 font-mono text-xs hover:border-primary">{`{${f.code}}`}</button>
            ))}
          </div>
        </div>
      </div>
      <section aria-label={previewLabel} className="min-w-0 rounded-md border border-border bg-card p-3">
        <p className="mb-2 text-xs font-semibold text-muted-foreground">{previewLabel}</p>
        {value.trim().length === 0 ? <p className="text-sm text-muted-foreground">Escreva o texto ou escolha um modelo para ver a prévia.</p>
          : result.isPending ? <Skeleton className="h-40" />
          : result.isError ? <p role="alert" className="text-sm text-crit-ink">Não foi possível montar a prévia. Confira a conexão; o texto não se perde.</p>
          : issues.length > 0 ? (
            <ul id={`${id}-issues`} role="alert" className="space-y-1 text-sm text-crit-ink">{issues.map((i) => <li key={`${i.line}-${i.message}`}>{i.message}</li>)}</ul>
          ) : (
            <>
              {missing.length > 0 ? <p role="note" className="mb-2 rounded-md border border-warn-soft bg-warn-soft px-2 py-1 text-xs text-warn-ink">Sem valor neste documento: {missing.map((m) => `{${m}}`).join(', ')}. Sai como "—".</p> : null}
              <TermsBlocks blocks={result.data?.blocks ?? []} />
            </>
          )}
      </section>
    </div>
  )
}
