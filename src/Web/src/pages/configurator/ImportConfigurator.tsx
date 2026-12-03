import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { useRef, useState } from 'react'
import {
  getListConfiguratorsQueryKey, importConfigurator, importConfiguratorRevision, previewConfiguratorSample, previewImportConfigurator, previewImportConfiguratorRevision,
  searchConfiguratorItems, useListConfiguratorSamples,
} from '@/api/generated/bemaqui'
import type { ImportInput, ImportPreview } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { ApiError } from '@/api/http'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip } from '@/components/ui/status-chip'
import { useCan } from '@/pages/use-can'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'
import { editorPath } from './configurator'
import { MAX_FILE_BYTES, previewSummary, SITUATION_LABEL } from './import-view'

const field = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm aria-[invalid=true]:border-crit'

interface Props {
  open: boolean
  onOpenChange: (open: boolean) => void
  /** Preenchido: importa como nova revisão deste configurador; vazio: configurador novo. */
  configuratorId?: string
  /** Chave do exemplo embutido ("Começar por um exemplo"); sem ela, o arquivo vem do computador. */
  sampleKey?: string
}

/**
 * Importar arquivo ou exemplo (CFG-02e CA 4 a 8 e 12): prévia em três partes (o que vem, itens e regras com erro), "Usar itens meus", "Importar assim mesmo".
 * Nada é gravado na prévia; a importação cria um rascunho e abre o editor.
 */
export function ImportConfigurator({ open, onOpenChange, configuratorId, sampleKey }: Props) {
  const navigate = useNavigate()
  const client = useQueryClient()
  const { options, renew } = useIdempotencyKey()
  const [file, setFile] = useState<{ name: string; text: string } | null>(null)
  const [preview, setPreview] = useState<ImportPreview | null>(null)
  const [mappings, setMappings] = useState<Record<string, ComboOption>>({})
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [problem, setProblem] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  const picked = useRef(new Map<string, ComboOption>())
  const isSample = !!sampleKey
  const canStock = useCan('inventory.create')
  const explanation = useListConfiguratorSamples({ query: { enabled: open && isSample } }).data?.find((s) => s.key === sampleKey)?.explanation

  const body = (over: Partial<ImportInput> = {}, maps: Record<string, ComboOption> = mappings): ImportInput => ({
    file: isSample ? null : file?.text ?? null,
    sampleKey: isSample ? sampleKey : null,
    code: configuratorId ? null : code || null,
    name: configuratorId ? null : name.trim() || null,
    mappings: Object.entries(maps).map(([c, o]) => ({ code: c, itemId: o.id })),
    ...over,
  })

  const run = async (input: ImportInput) => {
    setLoading(true)
    setProblem(null)
    try {
      const result = configuratorId
        ? await previewImportConfiguratorRevision(configuratorId, input)
        : isSample ? await previewConfiguratorSample(sampleKey, input) : await previewImportConfigurator(input)
      setPreview(result)
      if (!configuratorId) {
        setCode((current) => current || result.suggestedCode || result.configuratorCode || '')
        setName((current) => current || result.configuratorName || '')
      }
    } catch (error) {
      setPreview(null)
      setProblem(error instanceof ApiError ? error.message : 'Não foi possível ler o arquivo.')
    } finally {
      setLoading(false)
    }
  }

  const reset = () => { setFile(null); setPreview(null); setMappings({}); setCode(''); setName(''); setProblem(null); picked.current.clear() }

  const choose = async (chosen: File) => {
    if (chosen.size > MAX_FILE_BYTES) { setFile(null); setPreview(null); setProblem('O arquivo passa de 2 MB. Um arquivo do configurador é menor que isso.'); return }
    const text = await chosen.text()
    setFile({ name: chosen.name, text })
    setMappings({})
    await run({ ...body(), file: text })
  }

  const missing = preview?.items.filter((i) => i.situation === 'NotFound' || i.situation === 'Incompatible' || i.situation === 'Inactive') ?? []
  const search = async (term: string): Promise<ComboOption[]> => {
    const list = await searchConfiguratorItems({ q: term || undefined })
    return list.map((i) => ({ id: i.id, label: `${i.code} · ${i.name}`, hint: i.unitCode }))
  }
  const codeOk = !!configuratorId || /^[A-Z0-9-]{1,20}$/.test(code)
  const blocked = preview?.keyLocked === true
  const title = configuratorId ? 'Importar como nova revisão' : isSample ? 'Começar por um exemplo' : 'Importar arquivo'
  const verb = missing.some((i) => !mappings[i.code]) && missing.length > 0 ? 'Importar assim mesmo' : 'Importar'

  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} onOpen={() => { reset(); if (isSample) void run({ ...body(), sampleKey }) }} size="lg"
      verb={verb} done={configuratorId ? 'Revisão importada' : 'Configurador importado'} title={title}
      description={isSample
        ? (explanation ?? 'Um exemplo fictício para aprender.') + ' Nenhum item é criado no Estoque.'
        : 'Escolha um arquivo do configurador (JSON exportado pelo BemAqui). O resultado entra como rascunho, e nada é gravado antes de você confirmar.'}
      preconditions={[
        { ok: !!preview, text: loading ? 'Lendo o arquivo…' : isSample ? 'Aguarde a prévia do exemplo.' : 'Escolha o arquivo.' },
        { ok: codeOk, text: 'Informe o código com até 20 letras maiúsculas, dígitos ou hífen.' },
        { ok: !blocked, text: 'A chave de uma pergunta ou cálculo já liberado não pode mudar.' },
        { ok: preview?.canImport !== false, text: 'O arquivo tem problemas que impedem a importação.' },
      ]}
      onConfirm={async () => {
        const input = body()
        const saved = configuratorId ? await importConfiguratorRevision(configuratorId, input, options) : await importConfigurator(input, options)
        renew()
        await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() })
        await navigate({ to: editorPath(saved.configuratorId) as never })
      }}>
      <div className="space-y-4">
        {!isSample ? (
          <label className="block space-y-1 text-sm font-medium">
            <span>Arquivo (.json)</span>
            <input type="file" accept="application/json,.json" className="block w-full text-sm" aria-label="Arquivo do configurador"
              onChange={(e) => { const f = e.target.files?.[0]; if (f) void choose(f) }} />
            {file ? <span className="text-xs font-normal text-muted-foreground">{file.name}</span> : null}
          </label>
        ) : null}

        {loading ? <p role="status" className="text-sm text-muted-foreground">Lendo…</p> : null}
        {problem ? <p role="alert" className="rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">{problem} Exporte o arquivo de novo pelo BemAqui e tente outra vez.</p> : null}

        {preview ? (
          <>
            <section aria-label="O que vem" className="space-y-1 text-sm">
              <h3 className="font-semibold">O que vem no arquivo</h3>
              <p>{previewSummary(preview)}.</p>
              {preview.description ? <p className="text-muted-foreground">{preview.description}</p> : null}
            </section>

            {!configuratorId ? (
              <div className="grid gap-3 sm:grid-cols-2">
                <label className="block space-y-1 text-sm font-medium">
                  <span>Código</span>
                  <input value={code} maxLength={20} aria-invalid={!codeOk || !preview.codeAvailable} onChange={(e) => setCode(e.target.value.toUpperCase())} className={field} />
                  {!preview.codeAvailable && code === (preview.configuratorCode ?? '') ? <span className="text-xs font-normal text-warn-ink">Esse código já existe; sugerimos {preview.suggestedCode}.</span> : null}
                </label>
                <label className="block space-y-1 text-sm font-medium">
                  <span>Nome</span>
                  <input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} className={field} />
                </label>
              </div>
            ) : null}

            <section aria-label="Itens do Estoque" className="space-y-2 text-sm">
              <h3 className="font-semibold">Itens<Dica nome="Itens não encontrados" texto={CONFIGURATOR_DICAS.itensNaoEncontrados} /></h3>
              {preview.items.length === 0 ? <p className="text-muted-foreground">O arquivo não usa itens do Estoque.</p> : (
                <ul className="divide-y divide-border rounded-md border border-border">
                  {preview.items.map((item) => (
                    <li key={item.code} className="flex flex-wrap items-center gap-2 px-3 py-2">
                      <span className="font-semibold">{item.code}</span>
                      <span className="text-muted-foreground">{item.matchedName ?? item.name ?? ''}</span>
                      <StatusChip tone={SITUATION_LABEL[item.situation].tone}>{SITUATION_LABEL[item.situation].text}</StatusChip>
                      {item.uses.length > 0 && item.situation !== 'Matched' ? <span className="basis-full text-xs text-muted-foreground">Usado em: {item.uses.map((u) => u.label).join('; ')}</span> : null}
                      {missing.includes(item) ? (
                        <span className="basis-full">
                          <Combobox aria-label={`Usar item meu no lugar de ${item.code}`} queryKey={['cfg-import-items']} search={search} placeholder="Usar item meu"
                            selected={mappings[item.code] ?? null} value={mappings[item.code]?.id}
                            onChange={(option) => {
                              const next = { ...mappings }
                              if (option) next[item.code] = option; else delete next[item.code]
                              setMappings(next)
                              void run(body({}, next))
                            }} />
                        </span>
                      ) : null}
                    </li>
                  ))}
                </ul>
              )}
              {missing.length > 0 ? (
                <p className="text-xs text-muted-foreground">
                  Quem não achou par fica com a regra "Com erro" até você escolher um item. O sistema nunca cria item no Estoque.
                  {canStock ? <> <a href="/app/estoque/itens/novo" target="_blank" rel="noreferrer" className="font-semibold text-primary hover:underline">Cadastrar no Estoque</a>{preview ? <> e <button type="button" className="font-semibold text-primary hover:underline" onClick={() => void run(body())}>conferir de novo</button></> : null}.</> : null}
                </p>
              ) : null}
            </section>

            <section aria-label="Regras com erro" className="space-y-1 text-sm">
              <h3 className="font-semibold">Regras com erro</h3>
              {preview.rulesWithErrors === 0
                ? <p>Nenhuma regra com erro: tudo no arquivo tem par neste Estoque.</p>
                : <p className="text-warn-ink">{preview.rulesWithErrors} {preview.rulesWithErrors === 1 ? 'regra fica' : 'regras ficam'} "Com erro" até os itens serem escolhidos. A liberação só acontece sem erro.</p>}
              {preview.problems.length > 0 ? (
                <ul className="list-disc space-y-0.5 pl-5 text-crit-ink">{preview.problems.map((p) => <li key={p.path + p.message}>{p.message}</li>)}</ul>
              ) : null}
            </section>
          </>
        ) : null}
        {!preview && !loading && !problem && !isSample ? <p className="text-sm text-muted-foreground">Escolha um arquivo para ver o que ele traz antes de importar.</p> : null}
      </div>
    </ConfirmDialog>
  )
}
