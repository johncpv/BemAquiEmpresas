import { useId, useState } from 'react'
import { parseBrDecimal } from '@/lib/decimal'
import { cn } from '@/lib/utils'

export const input = 'w-full rounded-md border border-input bg-card px-2.5 py-1.5 text-sm tabular-nums aria-[invalid=true]:border-crit disabled:opacity-60'
export const btn = 'rounded-md border border-border bg-card px-3 py-1.5 text-sm font-semibold disabled:opacity-50'
export const btnPrimary = 'rounded-md bg-primary px-3 py-1.5 text-sm font-semibold text-primary-foreground disabled:opacity-50'

/** Campo com rótulo visível, ajuda opcional e o erro do servidor ligado por aria-describedby (o erro é anunciado, não só pintado). */
export function Field({ label, error, hint, className, children }: { label: string; error?: string; hint?: string; className?: string; children: (props: { id: string; 'aria-invalid': boolean; 'aria-describedby'?: string }) => React.ReactNode }) {
  const id = useId()
  const describedBy = [error ? `${id}-err` : '', hint ? `${id}-hint` : ''].filter(Boolean).join(' ') || undefined
  return (
    <div className={cn('space-y-1 text-sm', className)}>
      <label htmlFor={id} className="font-medium">{label}</label>
      {children({ id, 'aria-invalid': !!error, 'aria-describedby': describedBy })}
      {hint ? <p id={`${id}-hint`} className="text-xs text-muted-foreground">{hint}</p> : null}
      {error ? <p id={`${id}-err`} role="alert" className="text-xs text-crit-ink">{error}</p> : null}
    </div>
  )
}

/** Número em texto brasileiro: guarda o que foi digitado e só grava o número ao sair do campo; texto inválido fica marcado e não grava. */
export function NumberInput({ value, onChange, scale = 6, disabled, ...aria }: {
  value: number | null | undefined
  onChange: (value: number | null) => void
  scale?: number
  disabled?: boolean
  id?: string
  'aria-label'?: string
  'aria-invalid'?: boolean
  'aria-describedby'?: string
}) {
  const shown = value === null || value === undefined ? '' : String(value).replace('.', ',')
  const [text, setText] = useState<string | null>(null)
  const [bad, setBad] = useState(false)
  const commit = () => {
    if (text === null) return
    const parsed = text.trim() === '' ? null : parseBrDecimal(text, scale)
    if (text.trim() !== '' && parsed === null) {
      setBad(true)
      return
    }
    setBad(false)
    setText(null)
    onChange(parsed === null ? null : Number(parsed))
  }
  return (
    <input {...aria} inputMode="decimal" disabled={disabled} value={text ?? shown} aria-invalid={bad || aria['aria-invalid']}
      onChange={(e) => { setText(e.target.value); setBad(false) }} onBlur={commit}
      onKeyDown={(e) => { if (e.key === 'Enter') commit() }} className={cn(input, 'text-right')} />
  )
}
