import * as Dialog from '@radix-ui/react-dialog'
import { createContext, useContext, useState } from 'react'
import type { RuleInsights, UsageRef } from '@/api/generated/model'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'
import { type DependencyNode, REF_KIND_LABEL, countNodes, dependsOnTree, usedByTree } from './dependencies'
import { btn } from './fields'

interface UsageContextValue {
  insights: RuleInsights
  /** Vai até o elemento (a aba certa do editor). */
  go: (ref: UsageRef) => void
}

const UsageCtx = createContext<UsageContextValue | null>(null)
export const UsageProvider = UsageCtx.Provider

function Tree({ nodes, onGo }: { nodes: readonly DependencyNode[]; onGo: (ref: UsageRef) => void }) {
  return (
    <ul className="space-y-1 border-l border-border pl-3">
      {nodes.map((node) => (
        <li key={`${node.ref.kind}:${node.ref.id}`}>
          <button type="button" className="rounded-md px-1 py-0.5 text-left text-sm hover:bg-muted" onClick={() => onGo(node.ref)}>
            <span className="text-xs text-muted-foreground">{REF_KIND_LABEL[node.ref.kind] ?? node.ref.kind}: </span><span className="font-medium">{node.ref.label}</span>
          </button>
          {node.cycle ? <span className="ml-2 text-xs text-crit-ink">(círculo: volta a um valor já listado)</span> : null}
          {node.children.length > 0 ? <Tree nodes={node.children} onGo={onGo} /> : null}
        </li>
      ))}
    </ul>
  )
}

/**
 * "Usado em" de uma pergunta, constante técnica, cálculo ou tabela (CFG-02d CA 7): a árvore de tudo o que depende do valor, direto e indireto, com atalho para
 * cada um, e, no sentido inverso, "Depende de". É a visão completa dos chips "usa:". Sem o provedor (telas que não têm o configurador aberto) não aparece.
 */
export function UsedInButton({ id, label }: { id?: string | null; label: string }) {
  const ctx = useContext(UsageCtx)
  const [open, setOpen] = useState(false)
  if (!ctx || !id) return null
  const used = open ? usedByTree(ctx.insights, id) : []
  const depends = open ? dependsOnTree(ctx.insights, id) : []
  const direct = ctx.insights.usage.find((u) => u.id === id)?.usedBy.length ?? 0
  const go = (ref: UsageRef) => { setOpen(false); ctx.go(ref) }
  return (
    <Dialog.Root open={open} onOpenChange={setOpen}>
      <Dialog.Trigger className={btn} aria-label={`Ver onde ${label || 'este valor'} é usado`}>{direct > 0 ? `Usado em ${direct}` : 'Usado em'}</Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-[8vh] z-50 max-h-[84vh] w-[min(640px,calc(100vw-24px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">Onde {label || 'este valor'} é usado<Dica nome="Usado em" texto={CONFIGURATOR_DICAS.usadoEm} /></Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">Tudo o que depende dele, direto e indireto. Clique para ir até o elemento.</Dialog.Description>
          <section className="mt-4 space-y-2" aria-label="Usado em">
            <h3 className="text-sm font-semibold">Usado em {used.length > 0 ? <span className="font-normal text-muted-foreground tabular-nums">({countNodes(used)})</span> : null}</h3>
            {used.length === 0 ? <p className="text-sm text-muted-foreground">Nada usa este valor ainda. Use-o numa regra de material, num cálculo ou numa verificação.</p> : <Tree nodes={used} onGo={go} />}
          </section>
          <section className="mt-4 space-y-2" aria-label="Depende de">
            <h3 className="text-sm font-semibold">Depende de {depends.length > 0 ? <span className="font-normal text-muted-foreground tabular-nums">({countNodes(depends)})</span> : null}</h3>
            {depends.length === 0 ? <p className="text-sm text-muted-foreground">Este valor não depende de outro.</p> : <Tree nodes={depends} onGo={go} />}
          </section>
          <div className="mt-5 flex justify-end"><Dialog.Close className={btn}>Fechar</Dialog.Close></div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
