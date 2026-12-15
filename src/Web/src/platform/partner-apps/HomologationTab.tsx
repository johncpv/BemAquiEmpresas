import { markPartnerAppChecklistItem, movePartnerApp, unmarkPartnerAppChecklistItem, useGetPartnerAppChecklist } from '@/api/generated/bemaqui'
import type { PartnerAppChecklistView, PartnerAppDetail, PartnerChecklistItem } from '@/api/generated/model'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { ActionDialog } from './ActionDialog'
import { checklistProgress, checklistState } from './partner-app-rules'

const PRIMARY = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const SECONDARY = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'

/** Um item do checklist (CA 1 e 3): situação, quem confere, a evidência (data e chamada), o que falta e a marca do super admin. */
function ChecklistItemCard({ app, item, onChanged }: { app: PartnerAppDetail; item: PartnerChecklistItem; onChanged: () => Promise<void> }) {
  const state = checklistState(item.state)
  return (
    <li className={`space-y-2 rounded-md border border-border bg-card p-3 ${item.state === 'Pending' ? 'border-l-4 border-l-warn' : ''}`}>
      <div className="flex flex-wrap items-start justify-between gap-2">
        <p className="text-sm font-semibold"><span className="mr-2 tabular-nums text-muted-foreground">{item.code}</span>{item.title}</p>
        <StatusChip tone={state.tone}>{state.label}</StatusChip>
      </div>
      <p className="text-xs text-muted-foreground">Conferido por: {item.checkedBy}</p>
      {item.evidence.length > 0 ? (
        <ul aria-label={`Evidência do item ${item.code}`} className="space-y-1 text-sm">
          {item.evidence.map((e, i) => (
            <li key={`${e.at}-${i}`}><span className="tabular-nums text-muted-foreground">{formatDateTime(e.at)}</span> · <code className="text-xs">{e.text}</code></li>
          ))}
        </ul>
      ) : null}
      {item.missing.length > 0 && item.state !== 'Fulfilled' ? (
        <ul aria-label={`O que falta no item ${item.code}`} className="list-disc space-y-0.5 pl-5 text-sm text-muted-foreground">
          {item.missing.map((m) => <li key={m}>{item.state === 'NotApplicable' ? m : `Falta: ${m}`}</li>)}
        </ul>
      ) : null}
      {item.mark ? (
        <p className="text-sm">
          <span className="text-muted-foreground">Marcado por {item.mark.by ?? 'super admin'} em <span className="tabular-nums">{formatDateTime(item.mark.at)}</span>: </span>{item.mark.note}
        </p>
      ) : null}
      {item.canMark ? (
        <div className="flex flex-wrap gap-2">
          {item.mark ? (
            <ActionDialog verb="Desmarcar" done="Desmarcado" title={`Desmarcar o item ${item.code}?`} totp={false}
              description="A marca sai do checklist. A auditoria guarda quem marcou e a observação."
              onConfirm={async () => { await unmarkPartnerAppChecklistItem(app.clientId, item.code); await onChanged() }}
              trigger={<button type="button" className="text-sm font-semibold text-crit-ink">Desmarcar</button>} />
          ) : (
            <ActionDialog verb="Marcar como conferido" done="Marcado como conferido" title={`Marcar o item ${item.code} como conferido?`} totp={false} reason="note"
              description="Escreva o que foi conferido (ex.: termo assinado em 02/12, contato de segurança cadastrado). Fica registrado quem marcou."
              onConfirm={async ({ reason }) => { await markPartnerAppChecklistItem(app.clientId, item.code, { note: reason }); await onChanged() }}
              trigger={<button type="button" className={SECONDARY}>Marcar como conferido</button>} />
          )}
        </div>
      ) : null}
    </li>
  )
}

/** Cartão da promoção (CA 4 e 5): o botão fica desabilitado com o motivo enquanto houver pendente; com tudo cumprido, pede observação e 2FA. */
function PromoteCard({ app, view, onChanged, goTab }: { app: PartnerAppDetail; view: PartnerAppChecklistView; onChanged: () => Promise<void>; goTab: (tab: string) => void }) {
  if (app.status === 'Homologated') {
    return (
      <p role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md bg-ok-soft p-3 text-sm text-ok-ink">
        Aplicativo homologado. {app.hasLiveProductionSecret ? 'A credencial de produção já foi gerada.' : 'Próximo passo: gerar a credencial de produção.'}
        {app.hasLiveProductionSecret ? null : <button type="button" onClick={() => goTab('credenciais')} className={SECONDARY}>Gerar credencial de produção</button>}
      </p>
    )
  }
  if (app.status !== 'Certifying') {
    return <p role="note" className="rounded-md bg-info-soft p-3 text-sm text-info-ink">O checklist é conferido aqui enquanto o aplicativo está Em teste. A promoção fica disponível quando ele for enviado para homologação.</p>
  }
  return (
    <section aria-labelledby="promover" className="space-y-2 rounded-md border border-border bg-card p-4">
      <h2 id="promover" className="text-[17px] font-semibold">Promover a Homologado</h2>
      {view.canPromote
        ? <p className="text-sm text-muted-foreground">Todos os itens foram cumpridos. Depois da promoção, gere a credencial de produção.</p>
        : <p id="promover-motivo" role="note" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">{view.promoteBlockedReason}</p>}
      <ActionDialog verb="Promover a Homologado" done="Promovido a Homologado" title={`Promover o ${app.name} a Homologado?`} totp reason="note"
        description="A credencial de produção passa a poder ser gerada e o aplicativo pode ser liberado para empresas reais."
        onConfirm={async ({ totpCode, reason }) => {
          await movePartnerApp(app.clientId, { to: 'Homologated', reason, totpCode, version: app.version })
          await onChanged()
          notifySuccess('Próximo passo: gerar a credencial de produção.')
        }}
        trigger={<button type="button" disabled={!view.canPromote} aria-describedby={view.canPromote ? undefined : 'promover-motivo'} title={view.promoteBlockedReason ?? undefined}
          className={`${PRIMARY} disabled:opacity-60`}>Promover a Homologado</button>} />
    </section>
  )
}

/**
 * Aba Homologação (INT-17): o checklist do plano §8 com a evidência lida nas empresas de teste, os itens manuais com a marca do super admin e a promoção a
 * Homologado. A regra que vale é a do servidor; a tela só mostra.
 */
export function HomologationTab({ app, onChanged, goTab }: { app: PartnerAppDetail; onChanged: () => Promise<void>; goTab: (tab: string) => void }) {
  const checklist = useGetPartnerAppChecklist(app.clientId, { query: { enabled: app.status !== 'Draft' } })
  // onChanged recarrega o aplicativo, o histórico e este checklist.
  const refresh = onChanged

  if (app.status === 'Draft') {
    return <EmptyState title="O checklist começa quando o aplicativo vai para teste." description="Libere o aplicativo para teste, gere a credencial de teste e libere uma empresa de teste."
      action={<button type="button" onClick={() => goTab('cadastro')} className={PRIMARY}>Abrir Cadastro</button>} />
  }
  if (checklist.isPending) return <div className="space-y-3"><Skeleton className="h-24" /><Skeleton className="h-64" /></div>
  if (checklist.isError) return <ErrorState title="Não foi possível carregar o checklist." message="Tente de novo; a evidência é lida nas empresas de teste." onRetry={() => checklist.refetch()} />

  const view = checklist.data
  const progress = checklistProgress(view.items)
  const unread = view.sandboxes.filter((s) => !s.read)
  return (
    <div className="space-y-4">
      <section aria-labelledby="checklist" className="space-y-2 rounded-md border border-border bg-card p-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 id="checklist" className="text-[17px] font-semibold">Checklist de homologação</h2>
          <button type="button" onClick={() => void checklist.refetch()} disabled={checklist.isFetching} className={`${SECONDARY} disabled:opacity-60`}>
            {checklist.isFetching ? 'Conferindo…' : 'Conferir de novo'}
          </button>
        </div>
        <p className="text-sm">
          <span className="font-semibold tabular-nums">{progress.done} de {progress.total}</span> itens cumpridos.{' '}
          <span className="text-muted-foreground">Evidência dos últimos {view.windowDays} dias, conferida em <span className="tabular-nums">{formatDateTime(view.checkedAt)}</span>.</span>{' '}
          <Dica texto="Os itens do sistema viram Cumprido sozinhos quando o parceiro faz o passo na empresa de teste. Os manuais precisam da sua marca, com a observação do que foi conferido." />
        </p>
        {view.sandboxes.length === 0 ? (
          <p role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
            Nenhuma empresa de teste liberada para este aplicativo: os itens do sistema ficam pendentes.
            <button type="button" onClick={() => goTab('empresas')} className={SECONDARY}>Liberar empresa de teste</button>
          </p>
        ) : (
          <p className="text-sm text-muted-foreground">Empresas de teste lidas: {view.sandboxes.map((s) => s.key).join(', ')}.</p>
        )}
        {unread.length > 0 ? (
          <p role="note" className="rounded-md bg-warn-soft p-2 text-sm text-warn-ink">
            Não foi possível ler agora: {unread.map((s) => s.key).join(', ')}. Clique em Conferir de novo em instantes.
          </p>
        ) : null}
      </section>
      <PromoteCard app={app} view={view} onChanged={refresh} goTab={goTab} />
      <ol aria-label="Itens do checklist" className="space-y-2">
        {view.items.map((item) => <ChecklistItemCard key={item.code} app={app} item={item} onChanged={refresh} />)}
      </ol>
    </div>
  )
}
