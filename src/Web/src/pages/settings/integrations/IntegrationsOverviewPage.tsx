import { Link } from '@tanstack/react-router'
import { AppWindow, Check, Circle, FileText, Inbox, Landmark, Lock, type LucideIcon, MessageCircle, Minus, Plug, Store, Waypoints } from 'lucide-react'
import type { ReactNode } from 'react'
import { useGetIntegrationOverview, useListHelp } from '@/api/generated/bemaqui'
import type { HelpDocument, IntegrationCard, IntegrationFact, IntegrationItem, IntegrationStepState } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatDateTime, formatInstantDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { splitLink } from '@/pages/inicio/agenda'
import { PageHeading } from '@/shell/PageHeading'
import { IntegrationsNav } from './IntegrationsNav'
import { OutsideStepActions } from './OutsideStep'
import { RoadmapDownload } from './RoadmapDownload'
import { EMPTY_DESCRIPTION, EMPTY_TITLE, STEP_MARK_LABEL, type StepMark, annotatable, chipTone, isChecklistKey, stepsWithText, stripeClass } from './overview'

const ICONS: Record<string, LucideIcon> = { inter: Landmark, fiscal: FileText, conecta: Plug, whatsapp: MessageCircle, partner_apps: AppWindow, marketplaces: Store, events: Inbox }

const MARK_ICON: Record<StepMark, LucideIcon> = { done: Check, pending: Circle, outside: Waypoints, na: Minus }

const primary = 'inline-flex min-h-11 w-full items-center justify-center rounded-md bg-primary px-3 py-1.5 text-sm font-semibold text-primary-foreground sm:w-auto'
const secondary = 'inline-flex min-h-11 w-full items-center justify-center rounded-md border border-border bg-card px-3 py-1.5 text-sm font-semibold sm:w-auto'

function AppLink({ link, className, children }: { link: string; className?: string; children: ReactNode }) {
  const { to, search } = splitLink(link)
  return (
    <Link to={to} search={search as never} className={className}>
      {children}
    </Link>
  )
}

/**
 * Checklist da integração (ITG-02 e, no Inter, ITG-03): o passo de dentro marca sozinho; o de fora anotável ganha "Marcar como feito" com a data, a espera do
 * banco e o texto para cobrar. Uma conta por checklist (CA 6): <paramref name="accountId"/> é a conta da linha (nula antes de existir conta do Inter).
 * No fiscal (ITG-04), sem conta: o passo diz quem faz (a chave do Emissor é do suporte do BemAqui), a situação dita pelo backend e, no da contadora,
 * quantos campos faltam e "Baixar para a contadora". ITG-06: "Baixar roteiro" em PDF no fim do checklist (Inter por conta, fiscal, Conecta e WhatsApp).
 */
function Steps({ integration, steps: raw, help, accountId, canAct }: {
  integration: string
  steps: IntegrationStepState[]
  help?: HelpDocument
  accountId?: string | null
  canAct: boolean
}) {
  const steps = stepsWithText(raw, help)
  if (steps.length === 0) return null
  return (
    <div className="space-y-2">
      <ol className="space-y-1.5 text-sm">
        {steps.map((s) => {
          const Icon = s.origin === 'Outside' && s.mark !== 'done' ? Waypoints : MARK_ICON[s.mark]
          return (
            <li key={s.code} className="flex items-start gap-2">
              <Icon aria-hidden="true" className={cn('mt-0.5 size-4 shrink-0', s.mark === 'done' ? 'text-ok' : 'text-muted-foreground')} />
              <div className="min-w-0 flex-1">
                <span>{s.text}</span>
                {s.who ? <p className="text-xs text-muted-foreground">Quem faz: {s.who}</p> : null}
                {s.note ? <p className={cn('text-xs', s.mark === 'done' ? 'text-muted-foreground' : 'font-semibold')}>{s.note}</p> : null}
                {annotatable(s) && isChecklistKey(integration) ? (
                  <OutsideStepActions integration={integration} step={s} steps={raw} accountId={accountId} canAct={canAct} help={help} />
                ) : null}
              </div>
              <span className="shrink-0 text-xs text-muted-foreground">{s.origin === 'Outside' && s.mark === 'pending' ? 'Fora do sistema' : STEP_MARK_LABEL[s.mark]}</span>
            </li>
          )
        })}
      </ol>
      <RoadmapDownload integration={integration} accountId={accountId} />
    </div>
  )
}

/** Dados da conta funcionando (ITG-03 CA 7): validade do certificado, último aviso e última conferência do extrato. */
function Facts({ facts }: { facts?: IntegrationFact[] | null }) {
  if (!facts || facts.length === 0) return null
  return (
    <dl className="grid grid-cols-1 gap-x-3 gap-y-0.5 text-xs sm:grid-cols-2">
      {facts.map((f) => (
        <div key={f.code} className="flex flex-wrap gap-1">
          <dt className="text-muted-foreground">{f.label}:</dt>
          <dd className="tabular-nums">{f.code === 'certificate_not_after' ? formatInstantDate(f.at) : formatDateTime(f.at)}</dd>
        </div>
      ))}
    </dl>
  )
}

function Items({ integration, items, help, canAct }: { integration: string; items: IntegrationItem[]; help?: HelpDocument; canAct: boolean }) {
  return (
    <ul className="space-y-2" aria-label="Partes da integração">
      {items.map((item, index) => (
        <li key={`${item.link ?? ""}-${index}`} className="space-y-1 rounded-md border border-border p-3">
          <div className="flex flex-wrap items-center gap-2">
            {item.link ? (
              <AppLink link={item.link} className="min-w-0 flex-1 truncate font-semibold text-primary">
                {item.name}
              </AppLink>
            ) : (
              <span className="min-w-0 flex-1 truncate font-semibold">{item.name}</span>
            )}
            <StatusChip tone={chipTone(item.tone)}>{item.label}</StatusChip>
          </div>
          {item.detail ? <p className="text-sm text-muted-foreground">{item.detail}</p> : null}
          <Facts facts={item.facts} />
          <Steps integration={integration} steps={item.steps} help={help} accountId={item.subjectId} canAct={canAct} />
        </li>
      ))}
    </ul>
  )
}

/** Um cartão (parecer de UX): ícone, nome, chip, próximo passo, botão com verbo que leva à tela e "Ver detalhes"; expansor dos passos e das partes. */
function Card({ card, simulated, canAct, help, onRetry }: { card: IntegrationCard; simulated: boolean; canAct: boolean; help?: HelpDocument; onRetry: () => void }) {
  const Icon = card.state === 'Locked' ? Lock : (ICONS[card.key] ?? Plug)
  const hasSteps = card.state === 'Ready' && card.steps.length > 0
  const hasItems = card.state === 'Ready' && card.items.length > 0
  return (
    <article aria-labelledby={`integracao-${card.key}`} className={cn('flex flex-col gap-3 rounded-md border border-border bg-card p-4', stripeClass(card))}>
      <header className="flex flex-wrap items-center gap-2">
        <Icon aria-hidden="true" className="size-5 shrink-0 text-muted-foreground" />
        <h2 id={`integracao-${card.key}`} className="min-w-0 flex-1 font-semibold">
          {card.name}
        </h2>
        {card.state === 'Ready' ? <StatusChip tone={chipTone(card.tone)}>{card.label}</StatusChip> : null}
        {card.state === 'Locked' ? <StatusChip tone="neutral">Não liberada</StatusChip> : null}
        {simulated && card.state === 'Ready' ? <StatusChip tone="info">Simulado</StatusChip> : null}
      </header>
      {card.state === 'Failed' ? (
        <div role="alert" className="space-y-2 text-sm">
          <p>{card.nextStep}</p>
          <button type="button" onClick={onRetry} className={secondary}>
            Tentar de novo
          </button>
        </div>
      ) : (
        <>
          <p className="text-sm">{card.nextStep}</p>
          {card.summary ? <p className="text-sm tabular-nums text-muted-foreground">{card.summary}</p> : null}
        </>
      )}
      {card.state !== 'Failed' ? (
        <div className="flex flex-col gap-2 sm:flex-row sm:flex-wrap">
          {card.action ? (
            <AppLink link={card.action.link} className={primary}>
              {card.action.label}
            </AppLink>
          ) : null}
          <AppLink link={card.detailsLink} className={secondary}>
            {card.state === 'Locked' ? 'Saiba mais' : 'Ver detalhes'}
          </AppLink>
        </div>
      ) : null}
      {hasItems ? (
        <details className="group">
          <summary className="min-h-11 cursor-pointer py-2 text-sm font-semibold text-primary">{card.key === 'inter' ? 'Ver contas' : 'Ver partes'}</summary>
          <Items integration={card.key} items={card.items} help={help} canAct={canAct} />
        </details>
      ) : null}
      {hasSteps ? (
        <details className="group">
          <summary className="min-h-11 cursor-pointer py-2 text-sm font-semibold text-primary">Passos</summary>
          <Steps integration={card.key} steps={card.steps} help={help} accountId={card.items.length === 1 ? card.items[0].subjectId : null} canAct={canAct} />
        </details>
      ) : null}
    </article>
  )
}

/**
 * Configurações → Integrações → Visão geral (ITG-02): a Central, um cartão por integração dos módulos visíveis (ADR 0046), já ordenados pelo backend
 * (crítico, alerta, informativo, ok, não começou e o cadeado por último). A situação vem do dado; o botão leva à tela da ação. Falha de uma fonte vira o
 * cartão com erro e os outros continuam.
 */
export function IntegrationsOverviewPage() {
  const query = useGetIntegrationOverview({ query: { retry: false } })
  const help = useListHelp()
  const docs = Array.isArray(help.data) ? help.data : []
  const helpFor = (key: string) => docs.find((d) => d.key === key)
  const cards = query.data?.cards ?? []
  return (
    <>
      <PageHeading title="Integrações" description="O que a empresa tem integrado, o que falta e o que está parado, num lugar só." />
      <IntegrationsNav />
      {query.isPending ? (
        <div className="grid gap-3 md:grid-cols-2" role="status" aria-busy="true" aria-label="Carregando">
          {[0, 1, 2, 3].map((i) => (
            <Skeleton key={i} className="h-40" />
          ))}
        </div>
      ) : query.isError ? (
        <ErrorState
          message={query.error instanceof ApiError ? query.error.message : 'A situação das integrações não chegou. Verifique a conexão e tente de novo.'}
          onRetry={() => void query.refetch()}
        />
      ) : cards.length === 0 ? (
        <EmptyState title={EMPTY_TITLE} description={EMPTY_DESCRIPTION} />
      ) : (
        <div className="grid gap-3 md:grid-cols-2">
          {cards.map((card) => (
            <Card key={card.key} card={card} simulated={query.data?.simulated ?? false} canAct={query.data?.canAct ?? false} help={helpFor(card.helpKey)} onRetry={() => void query.refetch()} />
          ))}
        </div>
      )}
    </>
  )
}
