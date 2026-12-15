import { TriangleAlert } from 'lucide-react'
import { type ClipboardEvent, type KeyboardEvent, useEffect, useId, useRef, useState } from 'react'
import type { TableDoc } from '@/api/generated/model'
import { ColumnKind, ColumnRole } from '@/api/generated/model'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { cn } from '@/lib/utils'
import { COLUMN_ROLE_LABEL, normalizeNumber } from './configurator'
import { input } from './fields'

export interface ItemInfo { code: string; name: string; isActive: boolean }

interface Props {
  table: TableDoc
  label: string
  readOnly: boolean
  /** Erros por célula, `linha:coluna` (os locais e os do servidor). */
  errors: ReadonlyMap<string, string>
  items: ReadonlyMap<string, ItemInfo>
  onCell: (row: number, col: number, value: string) => void
  onPickItem: (row: number, col: number, option: ComboOption | null) => void
  searchItems: (term: string) => Promise<ComboOption[]>
  /** Ctrl+V na célula em foco (texto tabulado da planilha). */
  onPaste: (row: number, col: number, text: string) => void
  onActiveRow: (row: number | null) => void
}

const shown = (cell: string, kind: string) => (kind === ColumnKind.Number ? cell.replace('.', ',') : cell)

/**
 * Grade da tabela técnica (CA 24): `role="grid"` com cabeçalhos associados e teclado. Setas movem a célula; Enter ou F2 edita; Esc cancela; Tab sai da
 * grade (só a célula ativa entra na ordem de Tab); Ctrl+V cola a partir da célula em foco. O erro da célula é anunciado por `aria-invalid` e descrição.
 * Célula vazia na coluna Valor mostra ícone e o texto "Valor não cadastrado".
 */
export function TableGrid({ table, label, readOnly, errors, items, onCell, onPickItem, searchItems, onPaste, onActiveRow }: Props) {
  const base = useId()
  const [active, setActive] = useState({ r: 0, c: 0 })
  const [editing, setEditing] = useState<string | null>(null)
  const refocus = useRef(false)
  const rows = table.rows.length
  const cols = table.columns.length
  const cellId = (r: number, c: number) => `${base}-${r}-${c}`
  const r = Math.min(active.r, Math.max(0, rows - 1))
  const c = Math.min(active.c, Math.max(0, cols - 1))

  useEffect(() => {
    if (!refocus.current) return
    refocus.current = false
    document.getElementById(cellId(r, c))?.focus()
  })

  const go = (nr: number, nc: number) => {
    refocus.current = true
    const next = { r: Math.max(0, Math.min(rows - 1, nr)), c: Math.max(0, Math.min(cols - 1, nc)) }
    setActive(next)
    onActiveRow(next.r)
  }
  const startEdit = (row: number, col: number) => {
    if (readOnly) return
    setEditing(table.rows[row][col] ?? '')
  }
  const commit = (row: number, col: number, text: string) => {
    const column = table.columns[col]
    const value = column.kind === ColumnKind.Number ? (normalizeNumber(text) ?? text.trim()) : text.trim()
    onCell(row, col, value)
    setEditing(null)
  }

  const onKeyDown = (event: KeyboardEvent, row: number, col: number) => {
    if (editing !== null) return
    const step: Record<string, [number, number]> = { ArrowUp: [-1, 0], ArrowDown: [1, 0], ArrowLeft: [0, -1], ArrowRight: [0, 1] }
    if (step[event.key]) {
      event.preventDefault()
      go(row + step[event.key][0], col + step[event.key][1])
    } else if (event.key === 'Home') {
      event.preventDefault()
      go(row, 0)
    } else if (event.key === 'End') {
      event.preventDefault()
      go(row, cols - 1)
    } else if (event.key === 'Enter' || event.key === 'F2') {
      event.preventDefault()
      startEdit(row, col)
    } else if (event.key === 'Delete' || event.key === 'Backspace') {
      if (!readOnly && table.columns[col].kind !== ColumnKind.Item) {
        event.preventDefault()
        onCell(row, col, '')
      } else if (!readOnly) {
        event.preventDefault()
        onPickItem(row, col, null)
      }
    }
  }

  const handlePaste = (event: ClipboardEvent) => {
    if (readOnly || (event.target as HTMLElement).tagName === 'INPUT') return
    event.preventDefault()
    const at = (event.target as HTMLElement).closest('td')
    const row = at?.dataset.row === undefined ? r : Number(at.dataset.row)
    const col = at?.dataset.col === undefined ? c : Number(at.dataset.col)
    onPaste(row, col, event.clipboardData.getData('text'))
  }

  return (
    <div className="max-w-full overflow-x-auto rounded-md border border-border">
      <table role="grid" aria-label={label} aria-rowcount={rows + 1} aria-colcount={cols + 1} onPaste={handlePaste} className="w-full min-w-max border-collapse text-sm">
        <thead>
          <tr role="row" className="bg-muted text-left">
            <th role="columnheader" scope="col" className="w-12 px-2 py-1.5 text-right text-xs font-semibold text-muted-foreground">#</th>
            {table.columns.map((column, ci) => (
              <th key={column.id ?? ci} role="columnheader" scope="col" className="px-2 py-1.5 font-semibold">
                {column.label || 'Coluna'}{column.unitLabel ? ` (${column.unitLabel})` : ''}
                <span className="block text-xs font-normal text-muted-foreground">{COLUMN_ROLE_LABEL[column.role]}</span>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {table.rows.map((row, ri) => (
            <tr key={ri} role="row" aria-rowindex={ri + 2} className="border-t border-border">
              <th role="rowheader" scope="row" className="px-2 py-1 text-right text-xs font-normal tabular-nums text-muted-foreground">{ri + 1}</th>
              {table.columns.map((column, ci) => {
                const cell = row[ci] ?? ''
                const error = errors.get(`${ri}:${ci}`)
                const isActive = ri === r && ci === c
                const isEditing = isActive && editing !== null
                const emptyValue = cell === '' && column.role === ColumnRole.Value
                const item = column.kind === ColumnKind.Item && cell !== '' ? items.get(cell) : undefined
                return (
                  <td key={ci} id={cellId(ri, ci)} data-row={ri} data-col={ci} role="gridcell" aria-colindex={ci + 2} tabIndex={isActive ? 0 : -1} aria-invalid={error ? true : undefined}
                    aria-describedby={error ? `${cellId(ri, ci)}-err` : undefined} aria-readonly={readOnly || undefined}
                    onFocus={() => { if (!isActive) { setActive({ r: ri, c: ci }); onActiveRow(ri) } }}
                    onDoubleClick={() => startEdit(ri, ci)}
                    onKeyDown={(e) => onKeyDown(e, ri, ci)}
                    className={cn('min-w-28 px-2 py-1 align-middle outline-none focus-visible:ring-2 focus-visible:ring-ring', column.kind === ColumnKind.Number && 'text-right tabular-nums', error && 'bg-crit-soft')}>
                    {isEditing ? (
                      column.kind === ColumnKind.Item ? (
                        <Combobox aria-label={`${column.label}, linha ${ri + 1}`} queryKey={['configurator-items']} placeholder="Buscar pelo código ou nome" search={searchItems}
                          selected={item ? { id: cell, label: `${item.code} · ${item.name}` } : null}
                          onChange={(o) => { onPickItem(ri, ci, o); setEditing(null); refocus.current = true }} />
                      ) : (
                        <CellEditor initial={editing} label={`${column.label}, linha ${ri + 1}`} numeric={column.kind === ColumnKind.Number}
                          onCommit={(text, move) => { commit(ri, ci, text); if (move) go(ri + 1, ci); else refocus.current = true }}
                          onCancel={() => { setEditing(null); refocus.current = true }} />
                      )
                    ) : emptyValue ? (
                      <span className="inline-flex items-center gap-1 text-warn-ink"><TriangleAlert aria-hidden="true" className="size-3.5" />Valor não cadastrado</span>
                    ) : column.kind === ColumnKind.Item && cell !== '' ? (
                      <span>{item ? `${item.code} · ${item.name}` : 'Item não encontrado'}{item && !item.isActive ? ' (inativo)' : ''}</span>
                    ) : (
                      shown(cell, column.kind)
                    )}
                    {error ? <span id={`${cellId(ri, ci)}-err`} className="sr-only">{error}</span> : null}
                    {error && !isEditing ? <span aria-hidden="true" className="block text-xs text-crit-ink">{error}</span> : null}
                  </td>
                )
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** Editor de texto da célula: Enter grava e desce, Tab grava e sai, Esc cancela. */
function CellEditor({ initial, label, numeric, onCommit, onCancel }: { initial: string; label: string; numeric: boolean; onCommit: (text: string, moveDown: boolean) => void; onCancel: () => void }) {
  const [text, setText] = useState(numeric ? initial.replace('.', ',') : initial)
  const done = useRef(false)
  const finish = (move: boolean) => {
    if (done.current) return
    done.current = true
    onCommit(text, move)
  }
  return (
    <input autoFocus aria-label={label} inputMode={numeric ? 'decimal' : undefined} value={text} onChange={(e) => setText(e.target.value)} className={input}
      onKeyDown={(e) => {
        if (e.key === 'Enter') { e.preventDefault(); finish(true) }
        else if (e.key === 'Escape') { e.preventDefault(); done.current = true; onCancel() }
        else if (e.key === 'Tab') finish(false)
        e.stopPropagation()
      }}
      onBlur={() => finish(false)} />
  )
}
