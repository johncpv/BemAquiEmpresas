import * as Dialog from '@radix-ui/react-dialog'
import { useRef, useState } from 'react'
import type { SimWhy, SimWhyPart } from '@/api/generated/model'
import { cn } from '@/lib/utils'
import { btn } from './fields'
import { formatValue } from './simulation'

/**
 * "Por quê?" de um resultado (CFG-02b CA 11 e 14), reutilizado pela CFG-03a: a frase da regra, "Ver a fórmula", cada valor usado com rótulo, valor e
 * unidade (os que são cálculo abrem o "Por quê?" deles) e, em busca, a tabela, o que foi procurado e a linha escolhida. Nunca mostra custo (o servidor
 * não o envia). Abre com o foco no título e devolve o foco ao botão ao fechar.
 */
export function WhyButton({ why, ids, label = 'Por quê?', className }: { why: Readonly<Record<string, SimWhy>> | undefined; ids: readonly (string | null | undefined)[]; label?: string; className?: string }) {
  const known = ids.filter((id): id is string => !!id && !!why?.[id])
  if (!why || known.length === 0) return null
  return <WhyDialog why={why} ids={known} label={label} className={className} />
}

function WhyDialog({ why, ids, label, className }: { why: Readonly<Record<string, SimWhy>>; ids: readonly string[]; label: string; className?: string }) {
  const [open, setOpen] = useState(false)
  const [stack, setStack] = useState<string[][]>([])
  const title = useRef<HTMLHeadingElement>(null)
  const current = stack.length > 0 ? stack[stack.length - 1] : ids
  const entries = current.map((id) => why[id]).filter((w): w is SimWhy => !!w)
  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) setStack([]) }}>
      <Dialog.Trigger asChild><button type="button" className={cn('rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold', className)}>{label}</button></Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-[60] bg-foreground/30" />
        <Dialog.Content onOpenAutoFocus={(e) => { e.preventDefault(); title.current?.focus() }}
          className="fixed left-1/2 top-[8vh] z-[70] flex max-h-[84vh] w-[min(640px,calc(100vw-24px))] -translate-x-1/2 flex-col overflow-hidden rounded-md border border-border bg-popover text-popover-foreground shadow-lg max-sm:inset-0 max-sm:max-h-none max-sm:w-full max-sm:translate-x-0 max-sm:rounded-none">
          <div className="flex-1 space-y-4 overflow-y-auto p-5">
            <Dialog.Title ref={title} tabIndex={-1} className="text-base font-semibold outline-none">Por quê? {entries.length === 1 ? entries[0].title : `${entries.length} regras somadas no mesmo item`}</Dialog.Title>
            <Dialog.Description className="text-sm text-muted-foreground">De onde saiu este resultado, passo a passo. Nada aqui vira memorial.</Dialog.Description>
            {entries.map((entry) => <WhyEntry key={entry.id} entry={entry} onOpenUse={(target) => setStack([...stack, [target]])} showTitle={entries.length > 1} />)}
          </div>
          <div className="flex justify-end gap-2 border-t border-border p-3">
            {stack.length > 0 ? <button type="button" className={btn} onClick={() => setStack(stack.slice(0, -1))}>Voltar</button> : null}
            <Dialog.Close className={btn}>Fechar</Dialog.Close>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function WhyEntry({ entry, onOpenUse, showTitle }: { entry: SimWhy; onOpenUse: (id: string) => void; showTitle: boolean }) {
  return (
    <section aria-label={entry.title} className="space-y-3">
      {showTitle ? <h3 className="text-sm font-semibold">{entry.title}</h3> : null}
      {entry.included === false ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Esta regra não entrou na lista{entry.reason ? `: ${entry.reason}` : '.'}</p> : null}
      {entry.parts.map((part, i) => <WhyPart key={i} part={part} onOpenUse={onOpenUse} />)}
    </section>
  )
}

function WhyPart({ part, onOpenUse }: { part: SimWhyPart; onOpenUse: (id: string) => void }) {
  return (
    <div className="space-y-2 rounded-md border border-border p-3 text-sm">
      <p className="font-semibold">{part.title}{part.phrase ? <span className="font-normal">: {part.phrase}</span> : null}</p>
      <p className="tabular-nums">Resultado: <b>{formatValue(part.result)}</b></p>
      {part.uses.length > 0 ? (
        <ul aria-label="Valores usados" className="space-y-1">
          {part.uses.map((use) => (
            <li key={use.name} className="flex flex-wrap items-center justify-between gap-2">
              <span>{use.label}: <b className="tabular-nums">{formatValue(use.value)}{use.unit ? ` ${use.unit}` : ''}</b></span>
              {use.whyId ? <button type="button" className="rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold" onClick={() => onOpenUse(use.whyId!)}>Por quê? {use.label}</button> : null}
            </li>
          ))}
        </ul>
      ) : null}
      {part.lookups.length > 0 ? (
        <ul aria-label="Buscas em tabela" className="space-y-0.5 text-muted-foreground">
          {part.lookups.map((l, i) => (
            <li key={i}>Tabela {l.table}, coluna {l.column}: {l.row ? `linha ${l.row}` : 'nenhuma linha atendeu'}{l.keys ? ` (procurou ${l.keys})` : ''}</li>
          ))}
        </ul>
      ) : null}
      <details>
        <summary className="cursor-pointer font-medium">Ver a fórmula</summary>
        <code className="mt-1 block whitespace-pre-wrap break-words rounded bg-muted px-2 py-1 text-xs">{part.formula}</code>
      </details>
    </div>
  )
}
