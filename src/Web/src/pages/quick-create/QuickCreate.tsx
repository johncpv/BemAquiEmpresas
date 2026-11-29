import { useQueryClient } from '@tanstack/react-query'
import { type ReactNode, Suspense, useState } from 'react'
import { QuickCreateButton } from '@/components/form/quick-create'
import { SidePanel } from '@/components/ui/side-panel'
import { Skeleton } from '@/components/ui/states'
import { useCan } from '@/pages/use-can'
import { QUICK_KINDS, type QuickKindName } from './registry'
import type { QuickOption, QuickParams } from './types'

export type { QuickOption } from './types'

interface QuickCreateApi {
  /** Pode criar (camadas 1 a 3). Sem permissão, nada aparece. */
  allowed: boolean
  /** Abre o painel com o termo como nome sugerido. */
  start: (term?: string) => void
  /** Para o `onCreate` do Combobox ("Cadastrar … '{termo}'"); undefined sem permissão. */
  onCreate: ((term: string) => void) | undefined
  createLabel: string
  /** "+ Novo …" para o `action` do Field (null sem permissão). */
  button: ReactNode
  /** O painel aberto (ou null): renderize em qualquer lugar da tela. */
  panel: ReactNode
}

/**
 * Cadastro rápido (UX-02): "+ Novo …" ao lado de um campo de escolha abre o cadastro num painel lateral; ao salvar, atualiza as listas,
 * chama `onCreated` com o registro novo (o campo o seleciona) e fecha. Nada do formulário de baixo se perde: nada navega nem recarrega.
 */
export function useQuickCreate(kind: QuickKindName, onCreated: (option: QuickOption) => void, options?: { params?: QuickParams; refresh?: () => Promise<unknown> }): QuickCreateApi {
  const def = QUICK_KINDS[kind]
  const allowed = useCan(def.perm)
  const client = useQueryClient()
  const [term, setTerm] = useState<string | null>(null)
  const close = () => setTerm(null)
  const created = async (option: QuickOption) => {
    // Atualiza as listas antes de selecionar: o <select> do campo precisa da opção nova.
    await Promise.all(def.invalidate.map((key) => client.invalidateQueries({ queryKey: [key] })))
    await options?.refresh?.()
    onCreated(option)
    close()
  }
  const Body = def.body
  const panel = term === null ? null : (
    <Suspense fallback={<SidePanel open onOpenChange={(o) => { if (!o) close() }} title={def.button}><Skeleton className="h-64" /></SidePanel>}>
      <Body term={term} params={{ ...('params' in def ? def.params : {}), ...options?.params }} onCreated={created} onClose={close} />
    </Suspense>
  )
  const button = allowed ? <QuickCreateButton label={def.button} onClick={() => setTerm('')} /> : null
  return { allowed, start: (t = '') => setTerm(t), onCreate: allowed ? (t) => setTerm(t) : undefined, createLabel: def.create, button, panel }
}

/** O botão "+ Novo …" com o painel, para o `action` do Field. Sem a permissão de criar do módulo, não aparece (UX-02 CA 4). */
export function QuickCreate({ kind, onCreated, params, refresh }: { kind: QuickKindName; onCreated: (option: QuickOption) => void; params?: QuickParams; refresh?: () => Promise<unknown> }) {
  const quick = useQuickCreate(kind, onCreated, { params, refresh })
  return <>{quick.button}{quick.panel}</>
}
