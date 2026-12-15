import { Link } from '@tanstack/react-router'
import { useNavigation } from '@/navigation/navigation-context'

const linkClass = 'rounded-md border border-border px-3 py-1.5 font-semibold text-muted-foreground aria-[current=page]:border-primary aria-[current=page]:text-foreground'

/**
 * Subnavegação de Integrações (FND-16, BNK-01a, FIS-01, ITG-02): "Visão geral" (a Central), "Eventos recebidos", "Banco Inter" (com o Financeiro liberado e visível) e
 * "Emissor fiscal" (com o Fiscal liberado e visível); Conecta, Aplicativos conectados e WhatsApp (ATD-06a) com o módulo conecta.
 */
export function IntegrationsNav() {
  const { all } = useNavigation()
  const finance = all.find((m) => m.code === 'finance')
  const fiscal = all.find((m) => m.code === 'fiscal')
  const conecta = all.find((m) => m.code === 'conecta')
  const partners = all.find((m) => m.code === 'partner_apps')
  const conectaVisible = !!conecta && conecta.released && !conecta.hidden
  const partnersVisible = !!partners && partners.released && !partners.hidden
  const channels = all.find((m) => m.code === 'marketplaces')
  const channelsVisible = !!channels && channels.released && !channels.hidden
  return (
    <nav aria-label="Integrações" className="mb-4 flex flex-wrap gap-2 text-sm">
      {/* ITG-02: a Central é a primeira aba; exact para não ficar marcada nas sub-telas. */}
      <Link to="/app/configuracoes/integracoes" activeProps={{ 'aria-current': 'page' }} activeOptions={{ exact: true }} className={linkClass}>
        Visão geral
      </Link>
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
      {conectaVisible ? (
        <>
          <Link to="/app/configuracoes/integracoes/conecta" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
            Conecta
          </Link>
          {/* ATD-06a: o WhatsApp sai pelo Conecta, então a aba segue o módulo conecta. */}
          <Link to="/app/configuracoes/integracoes/whatsapp" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
            WhatsApp
          </Link>
        </>
      ) : null}
      {/* INT-06b CA 1: a lista de aplicativos aparece com o Conecta OU com os aplicativos parceiros liberados. */}
      {conectaVisible || partnersVisible ? (
        <Link to="/app/configuracoes/integracoes/aplicativos" activeProps={{ 'aria-current': 'page' }} activeOptions={{ exact: false }} className={linkClass}>
          Aplicativos
        </Link>
      ) : null}
      {/* MKT-00a CA 20: um só cartão de Canais de venda, só com o módulo liberado. */}
      {channelsVisible ? (
        <Link to="/app/configuracoes/integracoes/canais" activeProps={{ 'aria-current': 'page' }} className={linkClass}>
          Canais de venda
        </Link>
      ) : null}
    </nav>
  )
}
