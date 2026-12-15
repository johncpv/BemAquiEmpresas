import { SidePanel } from '@/components/ui/side-panel'
import { ErrorState, Skeleton } from '@/components/ui/states'

/** Painel enquanto o corpo do cadastro rápido busca o que precisa (UX-02b CA 7): carregando, ou o erro com "Tentar de novo". */
export function QuickPending({ title, failed, what, onRetry, onClose }: { title: string; failed: boolean; what: string; onRetry: () => void; onClose: () => void }) {
  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={title}>
      {failed ? <ErrorState title={`Não foi possível abrir o cadastro ${what}.`} onRetry={onRetry} /> : <Skeleton className="h-40" />}
    </SidePanel>
  )
}
