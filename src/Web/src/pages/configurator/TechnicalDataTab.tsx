import { Plus, Trash2, TriangleAlert } from 'lucide-react'
import { useMemo, useState } from 'react'
import type { ColumnDoc, ConstantDoc, TableDoc } from '@/api/generated/model'
import { ColumnKind, ColumnRole, TableKind } from '@/api/generated/model'
import type { ComboOption } from '@/components/form/combobox'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import {
  COLUMN_KIND_LABEL, COLUMN_ROLE_LABEL, LIMITS, TABLE_KIND_LABEL, carry, cellErrors, newConstant, newTable, normalizeNumber, sortByUpto, suggestKey, uidOf, uniqueKey,
  type TableServerErrors,
} from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, NumberInput, btn, btnPrimary, input } from './fields'
import { PasteDialog } from './PasteDialog'
import { resolveItemColumns } from './paste-items'
import { TableGrid, type ItemInfo } from './TableGrid'
import { UsedInButton } from './UsedIn'

interface Props {
  constants: ConstantDoc[]
  tables: TableDoc[]
  onConstants: (constants: ConstantDoc[]) => void
  onTables: (tables: TableDoc[]) => void
  readOnly: boolean
  canApprove: boolean
  /** Há alteração não salva: validar constante exige o rascunho salvo (o servidor valida o que está gravado). */
  dirty: boolean
  userNames: Readonly<Record<string, string>>
  constantErrors: Record<string, string>
  tableErrors: ReadonlyMap<number, TableServerErrors>
  otherKeys: readonly string[]
  items: ReadonlyMap<string, ItemInfo>
  addItems: (items: ReadonlyMap<string, ItemInfo>) => void
  searchItems: (term: string) => Promise<ComboOption[]>
  onValidate: (ids: string[]) => Promise<unknown>
  /** Passo do roteiro: a constante ou a célula certa recebe o foco. */
  selectedTable: number
  onSelectTable: (index: number) => void
}

/** Aba Dados técnicos (CA 17 a 25): constantes técnicas e tabelas técnicas. */
export function TechnicalDataTab(props: Props) {
  return (
    <div className="space-y-8">
      <ConstantsSection {...props} />
      <TablesSection {...props} />
    </div>
  )
}

function ConstantsSection({ constants, onConstants, readOnly, canApprove, dirty, userNames, constantErrors, otherKeys, tables, onValidate }: Props) {
  const [picked, setPicked] = useState<Set<string>>(new Set())
  const update = (index: number, patch: Partial<ConstantDoc>) => onConstants(constants.map((c, i) => {
    if (i !== index) return c
    // Valor mudou: volta a "A validar" (a regra do servidor, refletida na tela antes de salvar).
    const changed = 'value' in patch && patch.value !== c.value
    return carry(c, { ...c, ...patch, ...(changed ? { validationStatus: 'ToValidate' as const, validatedAt: null, validatedBy: null } : {}) })
  }))
  const add = () => onConstants([...constants, newConstant()])
  const takenFor = (index: number) => [...constants.filter((_, i) => i !== index).map((c) => c.key), ...otherKeys, ...tables.map((t) => t.key)]
  const pickable = constants.filter((c) => c.id && c.value !== null && c.validationStatus !== 'Validated')
  const toggle = (id: string) => setPicked((prev) => { const next = new Set(prev); if (!next.delete(id)) next.add(id); return next })
  const ids = [...picked].filter((id) => pickable.some((c) => c.id === id))

  return (
    <section aria-labelledby="constantes-titulo" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="constantes-titulo" className="text-base font-semibold">Constantes técnicas<Dica nome="Constante técnica" texto={CONFIGURATOR_DICAS.constante} /></h2>
        <span className="flex flex-wrap gap-2">
          {canApprove ? (
            <ConfirmDialog verb="Marcar como validado" done="Constantes validadas" title={`Marcar ${ids.length} ${ids.length === 1 ? 'constante' : 'constantes'} como validada${ids.length === 1 ? '' : 's'}?`}
              description="Fica registrado quem validou, quando e o valor. Mudar o valor depois volta a constante para 'A validar'."
              trigger={<button type="button" className={btn} disabled={ids.length === 0 || dirty} title={dirty ? 'Salve o rascunho antes de validar.' : undefined}>Marcar como validado</button>}
              preconditions={[{ ok: !dirty, text: 'Salve o rascunho antes de validar.' }]}
              onConfirm={async () => { await onValidate(ids); setPicked(new Set()) }} />
          ) : null}
          {readOnly ? null : <button type="button" className={btnPrimary} onClick={add} disabled={constants.length >= LIMITS.constants}><Plus aria-hidden="true" className="mr-1 inline size-4" />Nova constante</button>}
        </span>
      </div>
      {constants.length === 0 ? (
        <EmptyState title="Nenhuma constante técnica ainda."
          description="Constantes são valores da empresa usados nas regras, como rendimento, folga ou perda. Cadastre agora ou deixe para quando as regras pedirem."
          action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={add}>Nova constante</button>} />
      ) : (
        <div className="max-w-full overflow-x-auto rounded-md border border-border">
          <table className="w-full min-w-[44rem] border-collapse text-sm">
            <caption className="sr-only">Constantes técnicas</caption>
            <thead className="bg-muted text-left">
              <tr>
                {canApprove ? <th scope="col" className="w-8 px-2 py-1.5"><span className="sr-only">Escolher</span></th> : null}
                <th scope="col" className="px-2 py-1.5">Rótulo</th><th scope="col" className="px-2 py-1.5 text-right">Valor</th><th scope="col" className="px-2 py-1.5">Unidade</th>
                <th scope="col" className="px-2 py-1.5">Observação</th><th scope="col" className="px-2 py-1.5">Situação</th>{readOnly ? null : <th scope="col" className="px-2 py-1.5"><span className="sr-only">Excluir</span></th>}
              </tr>
            </thead>
            <tbody>
              {constants.map((c, i) => {
                const err = (f: string) => constantErrors[`[${i}].${f}`]
                const who = c.validatedBy ? userNames[c.validatedBy] ?? 'usuário' : ''
                const rowError = constantErrors[`[${i}]`]
                return (
                  <tr key={uidOf(c)} id={`constante-${i}`} tabIndex={-1} className="border-t border-border align-top">
                    {canApprove ? (
                      <td className="px-2 py-1.5"><input type="checkbox" aria-label={`Escolher ${c.label || 'constante'} para validar`} checked={!!c.id && picked.has(c.id)} disabled={!pickable.some((p) => p.id === c.id)}
                        onChange={() => c.id && toggle(c.id)} /></td>
                    ) : null}
                    <td className="min-w-48 px-2 py-1.5">
                      <input aria-label={`Rótulo da constante ${i + 1}`} value={c.label} maxLength={80} disabled={readOnly} aria-invalid={!!err('label')} className={input}
                        onChange={(e) => update(i, c.id || c.key !== '' ? { label: e.target.value } : { label: e.target.value, key: uniqueKey(suggestKey(e.target.value), takenFor(i)) })} />
                      {err('label') ? <p role="alert" className="text-xs text-crit-ink">{err('label')}</p> : null}
                      {rowError ? <p role="alert" className="text-xs text-crit-ink">{rowError}</p> : null}
                      <details className="mt-1 text-xs">
                        <summary className="cursor-pointer text-muted-foreground">Avançado</summary>
                        <input aria-label={`Chave da constante ${i + 1}`} value={c.key} maxLength={40} disabled={readOnly} aria-invalid={!!err('key')} className={cn(input, 'mt-1')} onChange={(e) => update(i, { key: e.target.value })} />
                        {err('key') ? <p role="alert" className="text-crit-ink">{err('key')}</p> : null}
                      </details>
                      <div className="mt-1"><UsedInButton id={c.id} label={c.label} /></div>
                    </td>
                    <td className="w-40 px-2 py-1.5">
                      <NumberInput aria-label={`Valor da constante ${i + 1}`} value={c.value} disabled={readOnly} aria-invalid={!!err('value')} onChange={(value) => update(i, { value })} />
                      {c.value === null ? <p className="mt-0.5 inline-flex items-center gap-1 text-xs text-warn-ink"><TriangleAlert aria-hidden="true" className="size-3.5" />Valor não cadastrado<Dica nome="Valor não cadastrado" texto={CONFIGURATOR_DICAS.valorNaoCadastrado} /></p> : null}
                      {err('value') ? <p role="alert" className="text-xs text-crit-ink">{err('value')}</p> : null}
                    </td>
                    <td className="w-24 px-2 py-1.5"><input aria-label={`Unidade da constante ${i + 1}`} value={c.unitLabel ?? ''} maxLength={12} disabled={readOnly} className={input} onChange={(e) => update(i, { unitLabel: e.target.value || null })} /></td>
                    <td className="min-w-40 px-2 py-1.5">
                      <input aria-label={`Observação da constante ${i + 1}`} value={c.notes ?? ''} maxLength={300} disabled={readOnly} aria-invalid={!!err('notes')} className={input} onChange={(e) => update(i, { notes: e.target.value || null })} />
                      {err('notes') ? <p role="alert" className="text-xs text-crit-ink">{err('notes')}</p> : null}
                    </td>
                    <td className="px-2 py-1.5">
                      {c.validationStatus === 'Validated'
                        ? <StatusChip tone="ok">Validado por {who}{c.validatedAt ? ` em ${formatInstantDate(c.validatedAt)}` : ''}</StatusChip>
                        : <StatusChip tone="warn">A validar<Dica nome="A validar" texto={CONFIGURATOR_DICAS.aValidar} /></StatusChip>}
                    </td>
                    {readOnly ? null : <td className="px-2 py-1.5"><button type="button" className={btn} aria-label={`Excluir a constante ${c.label || i + 1}`} onClick={() => onConstants(constants.filter((_, k) => k !== i))}><Trash2 aria-hidden="true" className="size-4" /></button></td>}
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}

function TablesSection(props: Props) {
  const { tables, onTables, readOnly, selectedTable, onSelectTable } = props
  const [creating, setCreating] = useState(false)
  const current = tables[Math.min(selectedTable, tables.length - 1)]
  const index = current ? tables.indexOf(current) : -1
  const allKeys = [...props.constants.map((c) => c.key), ...props.otherKeys]
  const create = (name: string, kind: TableDoc['kind']) => {
    const created = newTable(name, kind, [...tables.map((t) => t.key), ...allKeys])
    onTables([...tables, created])
    onSelectTable(tables.length)
  }

  return (
    <section aria-labelledby="tabelas-titulo" className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="tabelas-titulo" className="text-base font-semibold">Tabelas técnicas</h2>
        {readOnly ? null : <button type="button" className={btnPrimary} disabled={tables.length >= LIMITS.tables} onClick={() => setCreating(true)}><Plus aria-hidden="true" className="mr-1 inline size-4" />Nova tabela</button>}
      </div>
      <NewTableDialog open={creating} onOpenChange={setCreating} onCreate={create} />
      {tables.length === 0 ? (
        <EmptyState title="Nenhuma tabela técnica ainda."
          description="Tabelas escolhem um valor a partir de uma medida, como o perfil pelo vão ou o motor pela carga. Crie a primeira quando as regras precisarem."
          action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={() => setCreating(true)}>Nova tabela</button>} />
      ) : (
        <div className="grid gap-4 lg:grid-cols-[14rem_1fr]">
          <ul aria-label="Tabelas técnicas" className="space-y-1">
            {tables.map((t, i) => (
              <li key={uidOf(t)}>
                <button type="button" aria-current={i === index ? 'true' : undefined} onClick={() => onSelectTable(i)}
                  className={cn('w-full rounded-md border px-3 py-2 text-left text-sm', i === index ? 'border-primary bg-primary-soft font-semibold' : 'border-border bg-card')}>
                  {t.name || 'Tabela sem nome'}
                  <span className="block text-xs font-normal text-muted-foreground">{TABLE_KIND_LABEL[t.kind]} · {t.rows.length} {t.rows.length === 1 ? 'linha' : 'linhas'}</span>
                </button>
              </li>
            ))}
          </ul>
          {current ? <TableEditor key={uidOf(current)} {...props} table={current} index={index} /> : null}
        </div>
      )}
    </section>
  )
}

function NewTableDialog({ open, onOpenChange, onCreate }: { open: boolean; onOpenChange: (o: boolean) => void; onCreate: (name: string, kind: TableDoc['kind']) => void }) {
  const [name, setName] = useState('')
  const [kind, setKind] = useState<TableDoc['kind']>(TableKind.Exact)
  return (
    <ConfirmDialog open={open} onOpenChange={(o) => { onOpenChange(o); if (o) { setName(''); setKind(TableKind.Exact) } }} verb="Criar tabela" done="Tabela criada" title="Nova tabela técnica"
      description="Escolha o nome e como a linha é encontrada. As colunas iniciais já vêm montadas; você ajusta depois."
      preconditions={[{ ok: name.trim() !== '', text: 'Informe o nome da tabela.' }]}
      onConfirm={async () => onCreate(name.trim(), kind)}>
      <div className="space-y-3">
        <Field label="Nome">{(p) => <input {...p} value={name} maxLength={80} onChange={(e) => setName(e.target.value)} className={input} />}</Field>
        <fieldset className="space-y-1 text-sm">
          <legend className="font-medium">Tipo</legend>
          <label className="flex items-start gap-2"><input type="radio" name="tipo-tabela" checked={kind === TableKind.Exact} onChange={() => setKind(TableKind.Exact)} />
            <span><b className="font-semibold">Exata</b><Dica nome="Tabela exata" texto={CONFIGURATOR_DICAS.tabelaExata} /><span className="block text-xs text-muted-foreground">Acha a linha pela combinação exata das colunas "Procurar por".</span></span></label>
          <label className="flex items-start gap-2"><input type="radio" name="tipo-tabela" checked={kind === TableKind.Range} onChange={() => setKind(TableKind.Range)} />
            <span><b className="font-semibold">Por faixa</b><Dica nome="Tabela por faixa" texto={CONFIGURATOR_DICAS.tabelaFaixa} /><span className="block text-xs text-muted-foreground">Acha a primeira linha cujo "Até" é maior ou igual ao valor.</span></span></label>
        </fieldset>
      </div>
    </ConfirmDialog>
  )
}

function TableEditor({ table, index, tables, onTables, readOnly, tableErrors, items, addItems, searchItems }: Props & { table: TableDoc; index: number }) {
  const [row, setRow] = useState<number | null>(null)
  const server = tableErrors.get(index)
  const set = (next: TableDoc) => onTables(tables.map((t, i) => (i === index ? carry(t, next) : t)))
  const errors = useMemo(() => {
    const map = new Map<string, string>()
    for (const e of cellErrors(table)) map.set(`${e.row}:${e.col}`, e.message)
    server?.cells.forEach((message, key) => map.set(key, message))
    return map
  }, [table, server])
  const hasUpto = table.columns.some((c) => c.role === ColumnRole.Upto)
  const setCell = (r: number, c: number, value: string) => set({ ...table, rows: table.rows.map((line, i) => (i === r ? line.map((cell, k) => (k === c ? value : cell)) : line)) })
  const addRow = () => set({ ...table, rows: [...table.rows, table.columns.map(() => '')] })
  const setColumn = (ci: number, patch: Partial<ColumnDoc>) => set({ ...table, columns: table.columns.map((c, i) => (i === ci ? { ...c, ...patch } : c)) })
  const addColumn = () => {
    const key = uniqueKey(suggestKey('coluna') || 'coluna', table.columns.map((c) => c.key))
    set({ ...table, columns: [...table.columns, { id: null, key, label: 'Valor', kind: ColumnKind.Number, role: ColumnRole.Value, unitLabel: null }], rows: table.rows.map((line) => [...line, '']) })
  }
  const removeColumn = (ci: number) => set({ ...table, columns: table.columns.filter((_, i) => i !== ci), rows: table.rows.map((line) => line.filter((_, k) => k !== ci)) })
  const rowsLabel = `${table.rows.length} ${table.rows.length === 1 ? 'linha' : 'linhas'} de ${LIMITS.rows}`

  const pasteAt = async (r: number, c: number, text: string) => {
    const matrix = text.replace(/\r\n?/g, '\n').split('\n').filter((l, i, all) => l !== '' || i < all.length - 1).map((l) => l.split('\t'))
    const { ids, infos } = await resolveItemColumns(matrix, table.columns, c)
    addItems(infos)
    const rows = table.rows.map((line) => [...line])
    matrix.forEach((cells, dr) => {
      while (rows.length <= r + dr && rows.length < LIMITS.rows) rows.push(table.columns.map(() => ''))
      const target = rows[r + dr]
      if (!target) return
      cells.forEach((raw, dc) => {
        const col = c + dc
        if (col >= table.columns.length) return
        const cell = raw.trim()
        const kind = table.columns[col].kind
        target[col] = cell === '' ? '' : kind === ColumnKind.Number ? (normalizeNumber(cell) ?? cell) : kind === ColumnKind.Item ? (ids.get(cell.toLowerCase()) ?? cell) : cell
      })
    })
    set({ ...table, rows })
  }

  return (
    <div className="min-w-0 space-y-3">
      <div className="flex justify-end"><UsedInButton id={table.id} label={table.name} /></div>
      <fieldset disabled={readOnly} className="grid gap-3 sm:grid-cols-2">
        <legend className="sr-only">Dados da tabela</legend>
        <Field label="Nome da tabela" error={server?.other.name}>{(p) => <input {...p} value={table.name} maxLength={80} className={input} onChange={(e) => set({ ...table, name: e.target.value, key: table.id ? table.key : uniqueKey(suggestKey(e.target.value) || 'tabela', tables.filter((_, i) => i !== index).map((t) => t.key)) })} />}</Field>
        <Field label="Tipo" hint={table.id ? 'Travado depois de gravada.' : undefined}>
          {(p) => (
            <select {...p} value={table.kind} disabled={!!table.id} className={input} onChange={(e) => set({ ...table, kind: e.target.value as TableDoc['kind'] })}>
              {Object.values(TableKind).map((k) => <option key={k} value={k}>{TABLE_KIND_LABEL[k]}</option>)}
            </select>
          )}
        </Field>
        <details className="text-sm sm:col-span-2">
          <summary className="cursor-pointer font-medium">Avançado</summary>
          <div className="mt-2 max-w-xs"><Field label="Chave da tabela" error={server?.other.key}>{(p) => <input {...p} value={table.key} maxLength={40} className={input} onChange={(e) => set({ ...table, key: e.target.value })} />}</Field></div>
        </details>
      </fieldset>

      <details open={!table.id} className="rounded-md border border-border p-3 text-sm">
        <summary className="cursor-pointer font-semibold">Colunas ({table.columns.length} de {LIMITS.columns})</summary>
        {server?.other.columns ? <p role="alert" className="mt-1 text-xs text-crit-ink">{server.other.columns}</p> : null}
        <div className="mt-2 space-y-2">
          {table.columns.map((c, ci) => (
            <fieldset key={c.id ?? ci} disabled={readOnly} className="grid items-end gap-2 sm:grid-cols-[1fr_9rem_9rem_6rem_auto]">
              <legend className="sr-only">Coluna {ci + 1}</legend>
              <Field label="Rótulo" error={server?.other[`columns[${ci}].label`]}>{(p) => <input {...p} value={c.label} maxLength={80} className={input} onChange={(e) => setColumn(ci, c.id ? { label: e.target.value } : { label: e.target.value, key: uniqueKey(suggestKey(e.target.value) || 'coluna', table.columns.filter((_, i) => i !== ci).map((x) => x.key)) })} />}</Field>
              <Field label="Tipo">{(p) => <select {...p} value={c.kind} className={input} onChange={(e) => setColumn(ci, { kind: e.target.value as ColumnDoc['kind'] })}>{Object.values(ColumnKind).map((k) => <option key={k} value={k}>{COLUMN_KIND_LABEL[k]}</option>)}</select>}</Field>
              <Field label="Papel">{(p) => <select {...p} value={c.role} className={input} onChange={(e) => setColumn(ci, { role: e.target.value as ColumnDoc['role'] })}>{Object.values(ColumnRole).filter((r) => r !== ColumnRole.Upto || table.kind === TableKind.Range).filter((r) => r !== ColumnRole.Lookup || table.kind === TableKind.Exact).map((r) => <option key={r} value={r}>{COLUMN_ROLE_LABEL[r]}</option>)}</select>}</Field>
              <Field label="Unidade">{(p) => <input {...p} value={c.unitLabel ?? ''} maxLength={12} className={input} onChange={(e) => setColumn(ci, { unitLabel: e.target.value || null })} />}</Field>
              <button type="button" className={btn} aria-label={`Remover a coluna ${c.label || ci + 1}`} disabled={table.columns.length <= 1} onClick={() => removeColumn(ci)}><Trash2 aria-hidden="true" className="size-4" /></button>
            </fieldset>
          ))}
          {readOnly ? null : <button type="button" className={btn} disabled={table.columns.length >= LIMITS.columns} onClick={addColumn}>Adicionar coluna</button>}
          <p className="text-xs text-muted-foreground"><b className="font-semibold">Procurar por</b><Dica nome="Procurar por" texto={CONFIGURATOR_DICAS.procurarPor} /> acha a linha; <b className="font-semibold">Até</b> é o limite da faixa; <b className="font-semibold">Valor</b> é o que a tabela devolve.</p>
        </div>
      </details>

      <div className="flex flex-wrap items-center gap-2">
        {readOnly ? null : (
          <>
            <button type="button" className={btnPrimary} disabled={table.rows.length >= LIMITS.rows} onClick={addRow}>Adicionar linha</button>
            <button type="button" className={btn} disabled={row === null} onClick={() => { if (row !== null) { set({ ...table, rows: table.rows.filter((_, i) => i !== row) }); setRow(null) } }}>Remover a linha{row !== null ? ` ${row + 1}` : ' em foco'}</button>
            {hasUpto ? <button type="button" className={btn} onClick={() => set({ ...table, rows: sortByUpto(table) })}>Ordenar pela coluna Até</button> : null}
            <PasteDialog table={table} onApply={(rows, mode, infos) => { addItems(infos); set({ ...table, rows: mode === 'append' ? [...table.rows, ...rows] : rows }) }} />
          </>
        )}
        <span className="ml-auto text-xs tabular-nums text-muted-foreground">{rowsLabel}</span>
      </div>
      {server?.other[''] ? <p role="alert" className="text-sm text-crit-ink">{server.other['']}</p> : null}
      {table.rows.length === 0 ? (
        <EmptyState title="Esta tabela ainda não tem linhas." description="Adicione uma linha ou cole as células de uma planilha. A coluna 'Valor' pode ficar vazia até alguém cadastrar."
          action={readOnly ? undefined : <button type="button" className={btnPrimary} onClick={addRow}>Adicionar linha</button>} />
      ) : (
        <TableGrid table={table} label={`Linhas da tabela ${table.name || 'sem nome'}`} readOnly={readOnly} errors={errors} items={items} searchItems={searchItems}
          onCell={setCell} onActiveRow={setRow} onPaste={(r, c, text) => void pasteAt(r, c, text)}
          onPickItem={(r, c, option) => { if (option) addItems(new Map([[option.id, { code: option.label.split(' · ')[0], name: option.label.split(' · ').slice(1).join(' · '), isActive: true }]])); setCell(r, c, option?.id ?? '') }} />
      )}
    </div>
  )
}
