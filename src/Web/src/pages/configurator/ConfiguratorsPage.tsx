import { Link, useNavigate } from '@tanstack/react-router'
import type { ColumnDef } from '@tanstack/react-table'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { createConfigurator, getListConfiguratorsQueryKey, useListConfigurators } from '@/api/generated/bemaqui'
import type { ConfiguratorSummary } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { DataTable } from '@/components/data-table/DataTable'
import { useTableSearch } from '@/components/data-table/table-search'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import * as Menu from '@radix-ui/react-dropdown-menu'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { DEFAULT_NOTICE, editorPath, situationChips } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { ImportConfigurator } from './ImportConfigurator'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const field = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm aria-[invalid=true]:border-crit'

/**
 * Configurador de produto → Configuradores (CFG-01b CA 3 a 5): código, nome, situação, perguntas e liberação; busca por código ou nome, paginação
 * no servidor; vazio com "Novo configurador" (só com `configurator.create`).
 */
export function ConfiguratorsPage() {
  const [search] = useTableSearch()
  const query = useListConfigurators({ q: search.q, page: search.page, pageSize: search.pageSize })
  const canCreate = useCan('configurator.create')
  // Importar e o exemplo conferem os itens no Estoque (como a busca do editor): pedem editar além de criar.
  const canImport = useCan('configurator.edit')
  const columns: ColumnDef<ConfiguratorSummary>[] = [
    {
      id: 'code', header: 'Código', cell: ({ row: { original: r } }) => (
        <Link to={editorPath(r.id) as never} className="font-semibold text-primary hover:underline">{r.code}</Link>
      ),
    },
    { id: 'name', header: 'Nome', cell: ({ row: { original: r } }) => r.name },
    {
      id: 'situation', header: 'Situação', cell: ({ row: { original: r } }) => (
        <span className="flex flex-wrap gap-1">{situationChips(r).map((c) => <StatusChip key={c.label} tone={c.tone}>{c.label}</StatusChip>)}</span>
      ),
    },
    { id: 'questions', header: 'Perguntas', meta: { numeric: true, secondary: true }, cell: ({ row: { original: r } }) => r.questionCount },
    { id: 'released', header: 'Liberado em', meta: { secondary: true }, cell: ({ row: { original: r } }) => (r.releasedAt ? formatInstantDate(r.releasedAt) : '—') },
  ]
  return (
    <>
      <PageHeading title="Configuradores"
        description={<span className="inline-flex items-center">O modelo de cada família de produto: perguntas da obra, dados técnicos e regras.<Dica nome="Configurador" texto={CONFIGURATOR_DICAS.configurador} /></span>}
        actions={canCreate ? <CreateActions canImport={canImport} /> : undefined} />
      <DataTable label="Configuradores" columns={columns} query={query} getRowId={(r) => r.id} searchPlaceholder="Buscar pelo código ou nome"
        empty={{
          title: 'Nenhum configurador ainda.',
          description: 'Um configurador transforma as respostas de uma obra em lista de materiais.',
          action: canCreate ? <CreateActions empty canImport={canImport} /> : undefined,
        }} />
    </>
  )
}

/**
 * Três jeitos de começar (CFG-02e CA 12): "Novo configurador", "Importar arquivo" e "Começar por um exemplo". Com a lista vazia os três aparecem
 * como botões; com a lista cheia, o exemplo fica no menu "Mais ações" para não competir com o principal.
 */
function CreateActions({ empty = false, canImport }: { empty?: boolean; canImport: boolean }) {
  const [importing, setImporting] = useState(false)
  const [sample, setSample] = useState(false)
  const secondary = 'rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'
  return (
    <span className="flex flex-wrap items-center gap-2">
      <NewConfigurator />
      {canImport ? <button type="button" className={secondary} onClick={() => setImporting(true)}>Importar arquivo</button> : null}
      {!canImport ? null : empty ? (
        <button type="button" className={secondary} onClick={() => setSample(true)}>Começar por um exemplo<Dica nome="Exemplo" texto={CONFIGURATOR_DICAS.exemplo} /></button>
      ) : (
        <Menu.Root>
          <Menu.Trigger className={secondary}>Mais ações</Menu.Trigger>
          <Menu.Portal>
            <Menu.Content align="end" className="z-40 min-w-52 rounded-md border border-border bg-popover p-1 text-popover-foreground shadow-lg">
              <Menu.Item onSelect={() => setSample(true)} className="cursor-pointer rounded-sm px-2 py-1.5 text-sm outline-none data-[highlighted]:bg-muted">Começar por um exemplo</Menu.Item>
            </Menu.Content>
          </Menu.Portal>
        </Menu.Root>
      )}
      {importing ? <ImportConfigurator open onOpenChange={setImporting} /> : null}
      {sample ? <ImportConfigurator open onOpenChange={setSample} sampleKey="portao-sob-medida" /> : null}
    </span>
  )
}

/** "Novo configurador" (CA 5): código, nome, descrição e o aviso de responsabilidade já preenchido; nasce a revisão 0 em rascunho e abre o editor. */
function NewConfigurator() {
  const navigate = useNavigate()
  const client = useQueryClient()
  const { options, renew } = useIdempotencyKey()
  const [open, setOpen] = useState(false)
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [notice, setNotice] = useState(DEFAULT_NOTICE)
  const [problem, setProblem] = useState<Record<string, string>>({})
  const reset = () => { setCode(''); setName(''); setDescription(''); setNotice(DEFAULT_NOTICE); setProblem({}) }
  const codeOk = /^[A-Z0-9-]{1,20}$/.test(code)
  return (
    <ConfirmDialog open={open} onOpenChange={(o) => { setOpen(o); if (o) reset() }} verb="Criar configurador" done="Configurador criado"
      title="Novo configurador" description="Nasce a revisão 0 em rascunho. Você abre o editor em seguida para adicionar a primeira pergunta."
      trigger={<button type="button" className={primary}>Novo configurador</button>}
      preconditions={[{ ok: codeOk, text: 'Informe o código com até 20 letras maiúsculas, dígitos ou hífen.' }, { ok: name.trim() !== '', text: 'Informe o nome.' }, { ok: notice.trim() !== '', text: 'Informe o aviso de responsabilidade.' }]}
      onFieldErrors={(error: ApiError) => {
        const next: Record<string, string> = {}
        for (const [path, messages] of Object.entries(error.fields)) next[path.toLowerCase()] = messages.join(' ')
        setProblem(next)
        return Object.keys(next).length > 0
      }}
      onConfirm={async () => {
        const created = await createConfigurator({ code, name: name.trim(), description: description.trim() || null, responsibilityNotice: notice.trim() }, options)
        renew()
        await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() })
        await navigate({ to: editorPath(created.id) as never })
      }}>
      <div className="space-y-3">
        <label className="block space-y-1 text-sm font-medium">
          <span>Código<Dica nome="Código" texto="Letras maiúsculas, dígitos e hífen, até 20. Não muda depois de criado." /></span>
          <input value={code} maxLength={20} onChange={(e) => setCode(e.target.value.toUpperCase())} aria-invalid={!!problem.code} className={field} />
          {problem.code ? <span role="alert" className="text-xs text-crit-ink">{problem.code}</span> : null}
        </label>
        <label className="block space-y-1 text-sm font-medium">
          <span>Nome</span>
          <input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} aria-invalid={!!problem.name} className={field} />
          {problem.name ? <span role="alert" className="text-xs text-crit-ink">{problem.name}</span> : null}
        </label>
        <label className="block space-y-1 text-sm font-medium">
          <span>Descrição (opcional)</span>
          <textarea value={description} maxLength={500} rows={2} onChange={(e) => setDescription(e.target.value)} className={field} />
        </label>
        <label className="block space-y-1 text-sm font-medium">
          <span>Aviso de responsabilidade</span>
          <textarea value={notice} maxLength={500} rows={4} onChange={(e) => setNotice(e.target.value)} className={field} />
          <span className="text-xs font-normal text-muted-foreground">Aparece completo na hora de liberar uma revisão. Já vem com o texto sugerido.</span>
        </label>
      </div>
    </ConfirmDialog>
  )
}
