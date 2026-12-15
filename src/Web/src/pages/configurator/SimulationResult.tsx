import { AlertOctagon, AlertTriangle, ArrowLeftRight, Check, CircleDashed, HelpCircle, Minus, OctagonX, Plus } from 'lucide-react'
import type { ReactNode } from 'react'
import type { SimComparison, SimItem, SimLine, SimPendingNote, SimulationView } from '@/api/generated/model'
import { StatusChip, type StatusTone } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { plural } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn } from './fields'
import { SITUATION_LABEL, comparisonSummary, copyListText, formatQuantity, formatValue } from './simulation'
import { WhyButton } from './Why'
import { SimulationRouting } from './SimulationRouting'

const PENDING: Record<string, { label: string; icon: ReactNode; tone: StatusTone }> = {
  Consult: { label: 'Fora das regras', icon: <HelpCircle aria-hidden="true" className="size-3.5" />, tone: 'warn' },
  ToDefine: { label: 'Valor não cadastrado', icon: <CircleDashed aria-hidden="true" className="size-3.5" />, tone: 'warn' },
  Error: { label: 'Erro de cálculo', icon: <AlertOctagon aria-hidden="true" className="size-3.5" />, tone: 'crit' },
}

/** Chip de pendência com ícone e rótulo próprios: o estado nunca é só cor (CA 7). */
export function PendingChip({ kind }: { kind: string }) {
  const p = PENDING[kind]
  return p ? <StatusChip tone={p.tone}>{p.icon}{p.label}</StatusChip> : null
}

const SITUATION_ICON: Record<string, ReactNode> = {
  Equal: <Check aria-hidden="true" className="size-3.5" />,
  QuantityDifferent: <ArrowLeftRight aria-hidden="true" className="size-3.5" />,
  MissingInCalculated: <Minus aria-hidden="true" className="size-3.5" />,
  ExtraInCalculated: <Plus aria-hidden="true" className="size-3.5" />,
  Pending: <HelpCircle aria-hidden="true" className="size-3.5" />,
}
const SITUATION_TONE: Record<string, StatusTone> = { Equal: 'ok', QuantityDifferent: 'crit', MissingInCalculated: 'crit', ExtraInCalculated: 'crit', Pending: 'warn' }

function ItemName({ item }: { item: SimItem | null | undefined }) {
  if (!item) return <span className="text-muted-foreground">—</span>
  return <>{item.name}{!item.isActive ? <StatusChip tone="neutral" className="ml-2">Inativo</StatusChip> : null}</>
}

function Section({ id, title, children, aside }: { id: string; title: string; children: ReactNode; aside?: ReactNode }) {
  return (
    <section aria-labelledby={id} className="space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-2"><h3 id={id} className="text-sm font-semibold">{title}</h3>{aside}</div>
      {children}
    </section>
  )
}

/** O resultado da simulação (CA 6 a 11): Produto, Especificação, Verificações, Lista de materiais e Pendências, na ordem, com o "Por quê?" de cada linha. */
export function SimulationResult({ view, onGoRule, onCopied }: { view: SimulationView; onGoRule: (kind: string, id: string | null) => void; onCopied: () => void }) {
  const failedBlocks = view.checks.filter((c) => c.state === 'Failed' && c.severity === 'Block')
  const warns = view.checks.filter((c) => c.state === 'Failed' && c.severity === 'Warn')
  const passed = view.checks.filter((c) => c.state === 'Passed')
  const other = view.checks.filter((c) => c.state === 'Pending')
  const groups = groupLines(view.lines)
  const copy = async () => {
    await navigator.clipboard.writeText(copyListText(view.lines))
    onCopied()
  }
  return (
    <div className="space-y-5 text-sm">
      {view.blocked ? <p role="alert" className="flex items-center gap-2 rounded-md border border-crit bg-crit-soft px-3 py-2 font-semibold text-crit-ink"><OctagonX aria-hidden="true" className="size-4" />Esta combinação seria bloqueada</p> : null}
      {view.rulesWithError > 0 ? <p role="note" className="flex items-center gap-2 rounded-md border border-warn bg-warn-soft px-3 py-2 text-warn-ink"><AlertTriangle aria-hidden="true" className="size-4" />Há {plural(view.rulesWithError, 'regra com erro', 'regras com erro')}; o resultado pode estar incompleto.</p> : null}

      <Section id="sim-produto" title="Produto">
        {!view.product ? <p className="text-muted-foreground">Nenhuma regra do Produto foi definida.</p> : view.product.item ? (
          <p className="flex flex-wrap items-center gap-2"><b className="tabular-nums">{view.product.item.code}</b><span><ItemName item={view.product.item} /></span><WhyButton why={view.why} ids={[view.product.whyId]} /></p>
        ) : (
          <p className="flex flex-wrap items-center gap-2"><PendingChip kind={view.product.pending} /><span>{view.product.reason}</span><Dica nome="Fora das regras" texto={CONFIGURATOR_DICAS.foraDasRegras} /><WhyButton why={view.why} ids={[view.product.whyId]} /></p>
        )}
      </Section>

      {view.specification.length > 0 ? (
        <Section id="sim-especificacao" title="Especificação">
          <dl className="grid gap-x-4 gap-y-1 sm:grid-cols-2">
            {view.specification.map((s) => (
              <div key={s.key} className="flex flex-wrap items-baseline justify-between gap-2 border-b border-border py-1">
                <dt className="text-muted-foreground">{s.label}</dt>
                <dd className="flex items-center gap-2 font-medium tabular-nums">{s.pending !== 'None' ? <PendingChip kind={s.pending} /> : <>{formatValue(s.value)}{s.unit ? ` ${s.unit}` : ''}</>}<WhyButton why={view.why} ids={[s.whyId]} /></dd>
              </div>
            ))}
          </dl>
        </Section>
      ) : null}

      {view.checks.length > 0 ? (
        <Section id="sim-verificacoes" title="Verificações">
          <ul className="space-y-1">
            {failedBlocks.map((c) => <li key={c.id} className="flex flex-wrap items-center gap-2"><StatusChip tone="crit"><OctagonX aria-hidden="true" className="size-3.5" />Bloqueio</StatusChip><span>{c.message}</span><WhyButton why={view.why} ids={[c.whyId]} /></li>)}
            {warns.map((c) => <li key={c.id} className="flex flex-wrap items-center gap-2"><StatusChip tone="warn"><AlertTriangle aria-hidden="true" className="size-3.5" />Alerta</StatusChip><span>{c.message}</span><WhyButton why={view.why} ids={[c.whyId]} /></li>)}
            {other.map((c) => <li key={c.id} className="flex flex-wrap items-center gap-2"><StatusChip tone="warn"><HelpCircle aria-hidden="true" className="size-3.5" />Não conferida</StatusChip><span>{c.message}</span></li>)}
          </ul>
          {passed.length > 0 ? (
            <details>
              <summary className="cursor-pointer font-medium">{plural(passed.length, 'verificação aprovada', 'verificações aprovadas')}</summary>
              <ul className="mt-1 space-y-1">{passed.map((c) => <li key={c.id} className="flex flex-wrap items-center gap-2"><StatusChip tone="ok"><Check aria-hidden="true" className="size-3.5" />Aprovada</StatusChip><span>{c.label}</span><WhyButton why={view.why} ids={[c.whyId]} /></li>)}</ul>
            </details>
          ) : null}
        </Section>
      ) : null}

      <Section id="sim-lista" title="Lista de materiais" aside={view.lines.length > 0 ? <button type="button" className={btn} onClick={() => void copy()}>Copiar a lista</button> : null}>
        {view.lines.length === 0 ? <p className="text-muted-foreground">Nenhuma linha entrou na lista com estas respostas.</p> : groups.map((g) => (
          <div key={g.name} className="overflow-x-auto">
            {groups.length > 1 || g.name ? <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">{g.name || 'Sem grupo'}</h4> : null}
            <table className="w-full min-w-max border-collapse">
              <thead className="bg-muted text-left text-xs"><tr><th scope="col" className="px-2 py-1">Código</th><th scope="col" className="px-2 py-1">Item</th><th scope="col" className="px-2 py-1 text-right">Quantidade</th><th scope="col" className="px-2 py-1">Unidade</th><th scope="col" className="px-2 py-1 text-right">Perda %</th><th scope="col" className="px-2 py-1"><span className="sr-only">Por quê?</span></th></tr></thead>
              <tbody>
                {g.lines.map((l) => (
                  <tr key={l.sequence} className="border-t border-border align-top">
                    <td className="px-2 py-1 tabular-nums">{l.item?.code ?? '—'}</td>
                    <td className="px-2 py-1"><ItemName item={l.item} />{l.pending !== 'None' ? <span className="ml-2 inline-flex flex-wrap items-center gap-1"><PendingChip kind={l.pending} /></span> : null}{l.reason ? <span className="block text-xs text-muted-foreground">{l.reason}</span> : null}</td>
                    <td className="px-2 py-1 text-right tabular-nums">{l.pending === 'None' ? formatQuantity(l.quantity) : '—'}</td>
                    <td className="px-2 py-1">{l.item?.unitCode ?? ''}</td>
                    <td className="px-2 py-1 text-right tabular-nums">{l.scrapPct ? formatQuantity(l.scrapPct) : '—'}</td>
                    <td className="px-2 py-1 text-right"><WhyButton why={view.why} ids={l.whyIds} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ))}
        {view.skipped.length > 0 ? (
          <details>
            <summary className="cursor-pointer font-medium">Regras que não entraram ({view.skipped.length})</summary>
            <ul className="mt-1 space-y-1">{view.skipped.map((r) => <li key={r.ruleId} className="flex flex-wrap items-center gap-2"><span>{r.title}{r.reason ? `: ${r.reason}` : ''}</span><WhyButton why={view.why} ids={[r.whyId]} /></li>)}</ul>
          </details>
        ) : null}
      </Section>

      <SimulationRouting routing={view.routing} onGoRule={onGoRule} />

      {view.comparison && view.comparison.status !== 'NoExpected' ? <ComparisonTable comparison={view.comparison} /> : null}

      <Section id="sim-pendencias" title="Pendências" aside={<Dica nome="Pendência" texto={CONFIGURATOR_DICAS.pendencia} />}>
        {view.pendings.length === 0 ? <p className="text-muted-foreground">Nenhuma pendência.</p> : (
          <ul className="space-y-1.5">
            {view.pendings.map((p, i) => <PendingRow key={i} note={p} why={view.why} onGoRule={onGoRule} />)}
          </ul>
        )}
      </Section>
    </div>
  )
}

function PendingRow({ note, why, onGoRule }: { note: SimPendingNote; why: SimulationView['why']; onGoRule: (kind: string, id: string | null) => void }) {
  return (
    <li className="flex flex-wrap items-center gap-2 rounded-md border border-border px-2 py-1">
      <PendingChip kind={note.pending} />
      <span><b>{note.title}</b>: {note.reason}</span>
      <WhyButton why={why} ids={[note.whyId]} />
      {note.ruleKind ? <button type="button" className="rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold" onClick={() => onGoRule(note.ruleKind!, note.ruleId ?? null)}>Ver a regra</button> : null}
    </li>
  )
}

/** "Diferença para o esperado" (CA 18): Esperado, Calculado e Diferença por item, com a situação em texto e ícone. */
export function ComparisonTable({ comparison }: { comparison: SimComparison }) {
  return (
    <Section id="sim-diferenca" title="Diferença para o esperado" aside={<span className="font-semibold tabular-nums">{comparisonSummary(comparison)}</span>}>
      {comparison.unidentifiedPending > 0 ? <p role="note" className="text-warn-ink">{plural(comparison.unidentifiedPending, 'linha pendente sem item definido não foi comparada', 'linhas pendentes sem item definido não foram comparadas')}.</p> : null}
      <div className="overflow-x-auto">
        <table className="w-full min-w-max border-collapse">
          <thead className="bg-muted text-left text-xs"><tr><th scope="col" className="px-2 py-1">Item</th><th scope="col" className="px-2 py-1 text-right">Esperado</th><th scope="col" className="px-2 py-1 text-right">Calculado</th><th scope="col" className="px-2 py-1 text-right">Diferença</th><th scope="col" className="px-2 py-1">Situação</th></tr></thead>
          <tbody>
            {comparison.rows.map((r) => (
              <tr key={r.itemId} className="border-t border-border">
                <td className="px-2 py-1"><span className="tabular-nums">{r.code}</span> · {r.name}{!r.isActive ? <StatusChip tone="neutral" className="ml-2">Inativo</StatusChip> : null}</td>
                <td className="px-2 py-1 text-right tabular-nums">{formatQuantity(r.expected)}</td>
                <td className="px-2 py-1 text-right tabular-nums">{formatQuantity(r.calculated)}</td>
                <td className="px-2 py-1 text-right tabular-nums">{r.situation === 'Pending' ? '—' : formatQuantity(r.difference)}</td>
                <td className="px-2 py-1"><StatusChip tone={SITUATION_TONE[r.situation]}>{SITUATION_ICON[r.situation]}{SITUATION_LABEL[r.situation]}</StatusChip></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </Section>
  )
}

function groupLines(lines: readonly SimLine[]): { name: string; lines: SimLine[] }[] {
  const groups = new Map<string, SimLine[]>()
  for (const l of lines) {
    const name = l.group ?? ''
    groups.set(name, [...(groups.get(name) ?? []), l])
  }
  return [...groups.entries()].map(([name, list]) => ({ name, lines: list }))
}
