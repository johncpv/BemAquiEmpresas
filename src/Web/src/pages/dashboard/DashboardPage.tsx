import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { RefreshCw } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { getDownloadOwnerDashboardPdfUrl, refreshDashboard, useGetDashboardOverview } from '@/api/generated/bemaqui'
import type { AttentionAlert } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Aura } from '@/components/ui/aura'
import { DocumentActions } from '@/components/ui/document-actions'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { PageHeading } from '@/shell/PageHeading'
import { CashBox, DecisionsBox, KpiStrip } from './c-panel'
import { CommercialPanel } from './cards'
import { greetingOf, longDateOf, MOBILE_ORDER } from './dashboard'
import { ActiveProjectsPanel, BacklogPanel, DeliveriesPanel, MarginKpi, MrrKpi, ProductionPanel } from './owner-cards'

const TITLE = 'Painel do proprietário'
export const NO_CARDS_MESSAGE = 'Você ainda não tem acesso aos indicadores. Fale com o administrador.'
export const REFRESH_LIMITED = 'Aguarde alguns segundos para atualizar de novo.'
export const SNAPSHOT_DICA = 'O PDF é a fotografia do painel na hora em que você baixa: os mesmos números dos cards que você vê, em tabelas. Os números mudam com novos lançamentos.'

/** Cada card na posição do desktop e com a ordem do celular (400 px). */
const LAYOUT: Record<string, { Card: (p: { className?: string }) => ReactNode; span: string }> = {
  margin: { Card: MarginKpi, span: 'lg:col-span-4' },
  commercial: { Card: CommercialPanel, span: 'lg:col-span-8' },
  'active-projects': { Card: ActiveProjectsPanel, span: 'lg:col-span-12' },
  production: { Card: ProductionPanel, span: 'lg:col-span-6' },
  backlog: { Card: BacklogPanel, span: 'lg:col-span-3' },
  deliveries: { Card: DeliveriesPanel, span: 'lg:col-span-3' },
  mrr: { Card: MrrKpi, span: 'lg:col-span-6' },
}

/** Abaixo da faixa de indicadores e da linha "caixa + decisões": os demais blocos, na ordem do desktop. */
const REST = ['margin', 'commercial', 'active-projects', 'production', 'backlog', 'deliveries', 'mrr']

/**
 * Visão geral → Painel do proprietário (DSH-01a): cabeçalho com saudação, data e frase-resumo, "Atualizar", faixa "Atenção"
 * e os cards que o usuário vê, cada um com o seu endpoint e os seus estados (CA 2, 10, 11 e 13).
 */
export function DashboardPage() {
  const overview = useGetDashboardOverview()
  const client = useQueryClient()
  const [refreshing, setRefreshing] = useState(false)
  const [notice, setNotice] = useState<string>()

  const refresh = async () => {
    setNotice(undefined)
    setRefreshing(true)
    try {
      await refreshDashboard()
      await client.invalidateQueries({ predicate: (q) => String(q.queryKey[0]).startsWith('/api/v1/dashboard') })
    } catch (e) {
      setNotice(e instanceof ApiError && e.status === 429 ? REFRESH_LIMITED : 'Não foi possível atualizar agora. Tente de novo.')
    } finally {
      setRefreshing(false)
    }
  }

  const data = overview.data
  return (
    <div data-aura="" className="relative isolate space-y-4 overflow-hidden rounded-[20px] border border-border p-3 sm:p-5">
      <Aura intensity={0.7} className="absolute inset-0 -z-10" />
      <div className="flex flex-wrap items-start justify-between gap-3">
        <PageHeading title={data ? greetingOf(data.greeting, data.firstName) : TITLE} documentTitle={TITLE}>
          {data ? <p className="mt-1 text-sm text-muted-foreground">{longDateOf(data.today)}.{data.summary ? ' ' + data.summary : ''}</p> : null}
          {data ? <Attention alerts={data.attention} /> : null}
        </PageHeading>
        {data && data.cards.length > 0 ? (
          <div className="flex flex-col items-end gap-1">
            <div className="flex flex-wrap items-start justify-end gap-2">
              {/* EXP-05 CA 10: fotografia do painel (só os cards que você vê), com tabelas no lugar dos gráficos. */}
              <span className="inline-flex items-start">
                <DocumentActions url={getDownloadOwnerDashboardPdfUrl()} fileName={`painel-${data.today}.pdf`} />
                <Dica nome="Fotografia do painel" texto={SNAPSHOT_DICA} />
              </span>
              <button type="button" onClick={() => void refresh()} disabled={refreshing}
                className="inline-flex min-h-[44px] items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60">
                <RefreshCw aria-hidden="true" className={cn('size-4', refreshing && 'animate-spin')} />
                {refreshing ? 'Atualizando…' : 'Atualizar'}
              </button>
            </div>
            <p role="status" className="text-xs text-warn-ink">{notice}</p>
          </div>
        ) : null}
      </div>

      {overview.isPending ? (
        <div aria-busy="true" aria-label="Carregando o painel" className="grid gap-4 lg:grid-cols-3">
          <Skeleton className="h-28" /><Skeleton className="h-28" /><Skeleton className="h-28" /><Skeleton className="h-64 lg:col-span-2" /><Skeleton className="h-64" />
        </div>
      ) : overview.isError || !data ? (
        <ErrorState title="Não foi possível montar o painel." message="Verifique a conexão e tente de novo. Se continuar, fale com o suporte." onRetry={() => void overview.refetch()} />
      ) : data.cards.length === 0 ? (
        <EmptyState title={NO_CARDS_MESSAGE} description="O painel mostra o caixa, o faturamento, a inadimplência, o comercial, os projetos e a fábrica conforme os módulos a que você tem acesso." />
      ) : (
        // Abaixo de 1024 px as três faixas se desfazem (contents) e os cards empilham numa coluna só, na ordem do celular (MOBILE_ORDER).
        <div className="grid grid-cols-1 gap-3">
          <KpiStrip cards={data.cards} />
          {data.cards.includes('cash-forecast') || data.cards.includes('decisions') ? (
            <div className="contents lg:grid lg:grid-cols-[1.7fr_1fr] lg:gap-3">
              {data.cards.includes('cash-forecast') ? <CashBox className={cn(MOBILE_ORDER['cash-forecast'], 'lg:order-none')} /> : null}
              {data.cards.includes('decisions') ? <DecisionsBox className={cn(MOBILE_ORDER.decisions, 'lg:order-none')} /> : null}
            </div>
          ) : null}
          <div className="contents lg:grid lg:grid-cols-12 lg:gap-3">
            {REST.filter((code) => data.cards.includes(code)).map((code) => {
              const { Card, span } = LAYOUT[code]
              return <Card key={code} className={cn(MOBILE_ORDER[code], 'lg:order-none', span)} />
            })}
          </div>
        </div>
      )}
    </div>
  )
}

/** Avisos do dia como etiquetas ao lado do título (até 3): cada uma leva à ação; o detalhe fica na dica da etiqueta. */
function Attention({ alerts }: { alerts: AttentionAlert[] }) {
  if (alerts.length === 0) return null
  return (
    <ul aria-label="Atenção" className="mt-2 flex flex-wrap gap-2">
      {alerts.slice(0, 3).map((a) => (
        <li key={a.code}>
          <Link to={a.url as never} data-tone={a.tone} title={a.detail}
            className={cn('inline-flex min-h-[28px] items-center rounded-full px-3 text-xs font-semibold', a.tone === 'crit' ? 'bg-crit text-critical-foreground' : 'bg-warn-soft text-warn-ink')}>
            {a.title}
          </Link>
        </li>
      ))}
    </ul>
  )
}
