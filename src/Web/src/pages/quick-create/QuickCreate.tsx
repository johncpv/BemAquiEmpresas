import type { QuickKindName } from './registry'
import type { QuickOption, QuickParams } from './types'
import { useQuickCreate } from './use-quick-create'

/** O botão "+ Novo …" com o painel, para o `action` do Field. Sem a permissão de criar do módulo, não aparece (UX-02 CA 4). */
export function QuickCreate({ kind, onCreated, params, refresh }: { kind: QuickKindName; onCreated: (option: QuickOption) => void; params?: QuickParams; refresh?: () => Promise<unknown> }) {
  const quick = useQuickCreate(kind, onCreated, { params, refresh })
  return <>{quick.button}{quick.panel}</>
}
