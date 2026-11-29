import { Link } from '@tanstack/react-router'
import { useNavigation } from '@/navigation/navigation-context'

const linkClass = 'rounded-md border border-border px-3 py-1.5 font-semibold text-muted-foreground aria-[current=page]:border-primary aria-[current=page]:text-foreground'

/**
 * Subnavegação de Integrações (FND-16, BNK-01a, FIS-01): "Eventos recebidos", "Banco Inter" (com o Financeiro liberado e visível) e
 * "Emissor fiscal" (com o Fiscal liberado e visível); Conecta, Aplicativos conectados e WhatsApp (ATD-06a) com o módulo conecta.
 */
export function IntegrationsNav() {
  const { all } = useNavigation()
  const finance = all.find((m) => m.code === 'finance')
  const fiscal = all.find((m) => m.code === 'fiscal')
  const conecta = all.find((m) => m.code === 'conecta')
  return (
    <nav aria-label="Integrações" className="mb-4 flex flex-wrap gap-2 text-sm">
      <Link to="/app/configuracoes/integracoes/eventos" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
        Eventos recebidos
      </Link>
      {finance ? (
        <Link to="/app/configuracoes/integracoes/inter" activeProps={{ 'aria-current': 'page' }} activeOptions={{ exact: false }} className={linkClass}>
          Banco Inter
        </Link>
      ) : null}
      {fiscal && !fiscal.locked && fiscal.enabled ? (
        <Link to="/app/configuracoes/integracoes/emissor-fiscal" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
          Emissor fiscal
        </Link>
      ) : null}
      {/* INT-01 CA 2: com o módulo conecta liberado; fora de todos os perfis e sem exceção, fica oculto. */}
      {conecta && conecta.released && !conecta.hidden ? (
        <>
          <Link to="/app/configuracoes/integracoes/conecta" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
            Conecta
          </Link>
          <Link to="/app/configuracoes/integracoes/aplicativos" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
            Aplicativos conectados
          </Link>
          {/* ATD-06a: o WhatsApp sai pelo Conecta, então a aba segue o módulo conecta. */}
          <Link to="/app/configuracoes/integracoes/whatsapp" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
            WhatsApp
          </Link>
        </>
      ) : null}
    </nav>
  )
}
