import { useEffect, useMemo, useState } from 'react'
import type { TableDoc } from '@/api/generated/model'
import { ColumnKind } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { LIMITS, looksLikeHeader, parseTabular, previewPaste } from './configurator'
import { resolveItemColumns } from './paste-items'
import type { ItemInfo } from './TableGrid'
import { btn } from './fields'

/**
 * "Colar da planilha" (CA 23): texto tabulado, colunas casadas pela ordem, prévia com os erros por célula e gravação só com zero erro. Nada vai ao
 * servidor antes de confirmar (só a busca de item pelo código); o servidor valida de novo ao salvar.
 */
export function PasteDialog({ table, onApply }: { table: TableDoc; onApply: (rows: string[][], mode: 'replace' | 'append', infos: Map<string, ItemInfo>) => void }) {
  const [open, setOpen] = useState(false)
  const [text, setText] = useState('')
  const [header, setHeader] = useState<boolean | null>(null)
  const [mode, setMode] = useState<'replace' | 'append'>('replace')
  const [resolved, setResolved] = useState<{ key: string; ids: Map<string, string | null>; infos: Map<string, ItemInfo> }>({ key: '', ids: new Map(), infos: new Map() })
  const all = useMemo(() => parseTabular(text), [text])
  const detected = looksLikeHeader(all[0], table.columns)
  const useHeader = header ?? detected
  const matrix = useHeader ? all.slice(1) : all

  const key = `${useHeader}|${text}`
  useEffect(() => {
    if (!open || matrix.length === 0) return
    let live = true
    void resolveItemColumns(matrix, table.columns).then((r) => { if (live) setResolved({ key, ...r }) })
    return () => { live = false }
  }, [open, key]) // eslint-disable-line react-hooks/exhaustive-deps
  const resolving = matrix.length > 0 && resolved.key !== key

  const preview = useMemo(() => previewPaste(matrix, table, resolved.ids), [matrix, table, resolved])
  const total = (mode === 'append' ? table.rows.length : 0) + matrix.length
  const tooMany = total > LIMITS.rows
  const errorCount = preview.errors.length
  const errorAt = new Map(preview.errors.map((e) => [`${e.row}:${e.col}`, e.message]))

  return (
    <ConfirmDialog open={open} onOpenChange={(o) => { setOpen(o); if (o) { setText(''); setHeader(null); setMode('replace') } }} size="lg" verb={mode === 'replace' ? 'Substituir as linhas' : 'Acrescentar as linhas'} done="Linhas coladas"
      title="Colar da planilha" description="Copie as células na planilha e cole aqui. As colunas são casadas pela ordem. Nada é gravado antes de você salvar o rascunho."
      trigger={<button type="button" className={btn}>Colar da planilha</button>}
      preconditions={[
        { ok: matrix.length > 0, text: 'Cole ao menos uma linha.' },
        { ok: !resolving, text: 'Conferindo os itens pelo código…' },
        { ok: errorCount === 0, text: `Corrija ${errorCount} ${errorCount === 1 ? 'erro' : 'erros'} da prévia na planilha e cole de novo.` },
        { ok: !tooMany, text: `A tabela aceita até ${LIMITS.rows} linhas.` },
      ]}
      onConfirm={async () => onApply(preview.rows, mode, resolved.infos)}>
      <div className="space-y-3 text-sm">
        <label className="block space-y-1 font-medium">
          <span>Células da planilha</span>
          <textarea aria-label="Células da planilha" value={text} rows={5} onChange={(e) => setText(e.target.value)} placeholder={table.columns.map((c) => c.label).join('\t')}
            className="w-full rounded-md border border-input bg-card px-2.5 py-1.5 font-mono text-xs" />
        </label>
        <div className="flex flex-wrap items-center gap-4">
          <label className="inline-flex items-center gap-2"><input type="checkbox" checked={useHeader} onChange={(e) => setHeader(e.target.checked)} />A primeira linha é o cabeçalho</label>
          <label className="inline-flex items-center gap-2">
            <span>Ao confirmar</span>
            <select value={mode} onChange={(e) => setMode(e.target.value as 'replace' | 'append')} className="rounded-md border border-input bg-card px-2 py-1">
              <option value="replace">Substituir as linhas atuais</option>
              <option value="append">Acrescentar ao fim</option>
            </select>
          </label>
        </div>
        {preview.extraColumns > 0 ? <p role="note" className="text-xs text-muted-foreground">A planilha tem {preview.extraColumns} {preview.extraColumns === 1 ? 'coluna a mais' : 'colunas a mais'} que a tabela; elas ficam de fora.</p> : null}
        {matrix.length > 0 ? (
          <div>
            <p aria-live="polite" className="mb-1 font-medium tabular-nums">{matrix.length} {matrix.length === 1 ? 'linha' : 'linhas'} na prévia · {errorCount === 0 ? 'sem erros' : `${errorCount} ${errorCount === 1 ? 'erro' : 'erros'}`}</p>
            <div className="max-h-60 overflow-auto rounded-md border border-border">
              <table className="w-full min-w-max border-collapse text-xs">
                <thead className="bg-muted"><tr><th scope="col" className="px-2 py-1 text-right">#</th>{table.columns.map((c, i) => <th key={i} scope="col" className="px-2 py-1 text-left">{c.label}</th>)}</tr></thead>
                <tbody>
                  {preview.rows.slice(0, 50).map((row, r) => (
                    <tr key={r} className="border-t border-border">
                      <th scope="row" className="px-2 py-1 text-right font-normal tabular-nums text-muted-foreground">{r + 1}</th>
                      {row.map((cell, c) => {
                        const message = errorAt.get(`${r}:${c}`)
                        const item = table.columns[c].kind === ColumnKind.Item ? resolved.infos.get(cell) : undefined
                        return <td key={c} aria-invalid={message ? true : undefined} className={message ? 'bg-crit-soft px-2 py-1 text-crit-ink' : 'px-2 py-1 tabular-nums'}>{item ? `${item.code} · ${item.name}` : cell}{message ? <span className="block">{message}</span> : null}</td>
                      })}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {matrix.length > 50 ? <p className="mt-1 text-xs text-muted-foreground">Mostrando as 50 primeiras linhas; os erros valem para todas.</p> : null}
            {errorCount > 0 ? (
              <ul aria-label="Erros da prévia" className="mt-2 space-y-0.5 text-xs text-crit-ink">
                {preview.errors.slice(0, 20).map((e) => <li key={`${e.row}:${e.col}`}>Linha {e.row + 1}, {table.columns[e.col].label}: {e.message}</li>)}
                {preview.errors.length > 20 ? <li>E mais {preview.errors.length - 20}.</li> : null}
              </ul>
            ) : null}
          </div>
        ) : null}
      </div>
    </ConfirmDialog>
  )
}
