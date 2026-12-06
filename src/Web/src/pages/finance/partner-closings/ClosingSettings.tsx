import { useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { getListPartnerAdvanceOpeningsQueryKey, getListPartnerClosingsQueryKey, savePartnerAdvanceOpening, setPartnerClosingAutoAccept } from '@/api/generated/bemaqui'
import type { PartnerClosingRefusalView } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { MoneyInput } from '@/components/form/inputs'
import { TwoFactorCodeField } from '@/components/form/two-factor-code'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Dica } from '@/help/Dica'
import { useNavigation } from '@/navigation/navigation-context'
import { useCan } from '@/pages/use-can'
import { competenceLabel, DICAS, openingMissingOf, previousMonth } from './partner-closings'

const AUTO_ACCEPT_QUESTION = 'Aceitar sozinho quando não há divergência'

/**
 * Parâmetro "Aceitar sozinho quando não há divergência" (INT-09b CA 3): todos veem; só o Proprietário troca, com o código do autenticador (como a FIN-10a). Os outros
 * Proprietários são avisados pelo servidor.
 */
export function AutoAcceptToggle({ enabled }: { enabled: boolean }) {
  const client = useQueryClient()
  const { isOwner } = useNavigation()
  const [open, setOpen] = useState(false)
  const [code, setCode] = useState('')
  const id = useId()
  const send = async () => {
    await setPartnerClosingAutoAccept({ enabled: !enabled, seen: enabled, code })
    await client.invalidateQueries({ queryKey: getListPartnerClosingsQueryKey() })
  }

  return (
    <div className="mb-4 rounded-md border border-border bg-card px-3 py-2 text-sm">
      <label htmlFor={id} className="flex items-center gap-2">
        <input id={id} type="checkbox" checked={enabled} disabled={!isOwner} onChange={() => { setCode(''); setOpen(true) }} className="size-4 accent-primary" />
        <span className="font-medium">{AUTO_ACCEPT_QUESTION}</span>
        <Dica nome={AUTO_ACCEPT_QUESTION} texto={DICAS.autoAceite} />
      </label>
      <p className="mt-1 text-xs text-muted-foreground">
        {isOwner ? 'Trocar pede o código do autenticador e avisa os outros Proprietários.' : 'Só o Proprietário troca esta regra.'}
      </p>
      <ConfirmDialog size="lg" verb={enabled ? 'Desligar' : 'Ligar'} done={enabled ? 'Aceite automático desligado' : 'Aceite automático ligado'}
        title="Confirme com o código do autenticador" open={open} onOpenChange={setOpen}
        description={enabled
          ? 'Os próximos fechamentos vão esperar o aceite de uma pessoa do Financeiro.'
          : 'O fechamento que chegar com o caixa conferido com os lotes do mês, sem aviso, sem ajuste e com todos os contratos ativos será aceito sozinho e lançado no DRE. Senão, ele espera uma pessoa.'}
        preconditions={[{ ok: code.length === 6, text: 'Código do autenticador com 6 dígitos.' }]}
        recovery={{ verb: 'Recarregar', when: (c) => c === 'parameters_changed', onSelect: () => client.invalidateQueries({ queryKey: getListPartnerClosingsQueryKey() }) }}
        onConfirm={send}>
        <TwoFactorCodeField code={code} onChange={setCode} />
      </ConfirmDialog>
    </div>
  )
}

/**
 * "Informar saldo de abertura" (decisão do PO na INT-09b, falha fechada): na recusa por advances_opening_missing, o Financeiro informa o saldo de adiantamentos anterior à
 * integração, já preenchido com o que o aplicativo mandou e a competência anterior à recusada. Depois o aplicativo manda o fechamento de novo.
 */
export function OpeningAction({ refusal }: { refusal: PartnerClosingRefusalView }) {
  const canApprove = useCan('finance.approve')
  const missing = openingMissingOf(refusal.reasons)
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const first = missing[0]
  const [contract, setContract] = useState(first?.contractExternalId ?? '')
  const [amount, setAmount] = useState<string | null>(first?.informed !== null && first?.informed !== undefined ? String(first.informed) : null)
  const [month, setMonth] = useState(previousMonth(refusal.competence))
  if (missing.length === 0 || !canApprove) return null

  const pick = (externalId: string) => {
    setContract(externalId)
    const informed = missing.find((m) => m.contractExternalId === externalId)?.informed
    setAmount(informed !== null && informed !== undefined ? String(informed) : null)
  }

  const save = async () => {
    try {
      await savePartnerAdvanceOpening({ clientId: refusal.clientId, contractExternalId: contract, amount: amount === null ? null : Number(amount), competence: month }, idempotency.options)
    } finally {
      idempotency.renew()
    }

    await Promise.all([
      client.invalidateQueries({ queryKey: getListPartnerClosingsQueryKey() }),
      client.invalidateQueries({ queryKey: getListPartnerAdvanceOpeningsQueryKey() }),
    ])
  }

  return (
    <ConfirmDialog verb="Salvar saldo" done="Saldo de abertura salvo. Peça ao aplicativo para mandar o fechamento de novo." title="Informar saldo de abertura"
      description={`Saldo de adiantamentos que o cliente já tinha antes da integração com ${refusal.appName}. Depois que um fechamento aceito usar o saldo, ele não muda mais.`}
      onOpen={() => { pick(first?.contractExternalId ?? ''); setMonth(previousMonth(refusal.competence)) }}
      preconditions={[{ ok: contract.length > 0, text: 'Escolha o contrato.' }, { ok: amount !== null, text: 'Informe o saldo.' }, { ok: /^\d{4}-\d{2}$/.test(month), text: 'Informe o mês.' }]}
      trigger={<button type="button" className="mt-2 rounded-md bg-primary px-3 py-1.5 text-sm font-semibold text-primary-foreground">Informar saldo de abertura</button>}
      onConfirm={save}>
      <Field label="Contrato (código do aplicativo)" required>
        {(p) => (
          <select {...p} value={contract} onChange={(e) => pick(e.target.value)} className={inputClass}>
            {missing.map((m) => <option key={m.contractExternalId} value={m.contractExternalId}>{m.contractExternalId}</option>)}
          </select>
        )}
      </Field>
      <Field label="Saldo de abertura" required hint="Vem preenchido com o saldo inicial que o aplicativo mandou. Confira com o aplicativo antes de salvar.">
        {(p) => <MoneyInput {...p} value={amount} onChange={setAmount} />}
      </Field>
      <Field label="Saldo até o fim de" required hint={`O mês antes do primeiro fechamento com adiantamentos (${competenceLabel(refusal.competence)}).`}>
        {(p) => <input {...p} type="month" value={month} onChange={(e) => setMonth(e.target.value)} className={inputClass} />}
      </Field>
      <p className="inline-flex items-center text-xs text-muted-foreground">O que é o saldo de abertura<Dica nome="Saldo de abertura" texto={DICAS.abertura} /></p>
    </ConfirmDialog>
  )
}
