import { Link } from '@tanstack/react-router'
import type { ContractResultClosings } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { Dica } from '@/help/Dica'
import { competenceLabel } from '@/pages/finance/partner-closings/partner-closings'

const DICA = 'O resultado que o aplicativo parceiro mandou no fechamento mensal, depois do aceite no Financeiro. Não há título a pagar por trás: o número vem do fechamento.'

/**
 * Fechamentos do aplicativo no resultado do contrato (INT-09b CA 6 e 7): por competência, receita, deduções, custo de repasse, taxa, ajustes (com a competência de origem) e
 * resultado. Custo de repasse, taxa e resultado chegam nulos sem projects.view_cost: a coluna mostra "—".
 */
export function ContractClosingsSection({ closings }: { closings: ContractResultClosings }) {
  const withCost = closings.result !== null && closings.result !== undefined
  const cell = (value: number | null | undefined) => (value === null || value === undefined ? '—' : <Money value={value} highlightNegative />)
  return (
    <section aria-labelledby="resultado-fechamentos" className="rounded-md border border-border bg-card p-4">
      <h3 id="resultado-fechamentos" className="mb-3 inline-flex items-center text-sm font-semibold">Fechamentos do aplicativo<Dica nome="Fechamentos do aplicativo" texto={DICA} /></h3>
      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <caption className="sr-only">Resultado do contrato por fechamento do aplicativo</caption>
          <thead className="text-left text-xs text-muted-foreground">
            <tr>
              <th scope="col" className="py-2">Competência</th>
              <th scope="col" className="text-right">Receita</th>
              <th scope="col" className="text-right">Deduções</th>
              <th scope="col" className="text-right">Repasses</th>
              <th scope="col" className="text-right">Taxas</th>
              <th scope="col" className="text-right">Ajustes</th>
              <th scope="col" className="text-right">Resultado</th>
            </tr>
          </thead>
          <tbody>
            {closings.items.map((c) => (
              <tr key={c.closingId} className="border-t border-border">
                <th scope="row" className="py-2 text-left font-normal">
                  <Link to="/app/financeiro/fechamentos/$id" params={{ id: c.closingId }} className="font-semibold text-primary hover:underline tabular-nums">
                    Fechamento {competenceLabel(c.competence)}
                  </Link>
                  <span className="block text-xs text-muted-foreground">
                    {c.appName}{c.adjustsCompetences.length > 0 ? ` · ajusta ${c.adjustsCompetences.map(competenceLabel).join(', ')}` : ''}
                  </span>
                </th>
                <td className="text-right"><Money value={c.revenue} /></td>
                <td className="text-right"><Money value={c.taxDeductions} /></td>
                <td className="text-right">{cell(c.passThroughCosts)}</td>
                <td className="text-right">{cell(c.fees)}</td>
                <td className="text-right"><Money value={c.adjustments} highlightNegative /></td>
                <td className="text-right font-semibold">{cell(c.result)}</td>
              </tr>
            ))}
            <tr className="border-t border-border font-semibold">
              <th scope="row" className="py-2 text-left">Total</th>
              <td className="text-right"><Money value={closings.revenue} /></td>
              <td className="text-right"><Money value={closings.taxDeductions} /></td>
              <td className="text-right">{cell(closings.passThroughCosts)}</td>
              <td className="text-right">{cell(closings.fees)}</td>
              <td className="text-right"><Money value={closings.adjustments} highlightNegative /></td>
              <td className="text-right">{cell(closings.result)}</td>
            </tr>
          </tbody>
        </table>
      </div>
      {withCost ? null : <p role="note" className="mt-2 text-xs text-muted-foreground">Repasses, taxas e resultado exigem a permissão de ver custo.</p>}
    </section>
  )
}
