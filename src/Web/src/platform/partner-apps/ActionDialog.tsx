import { type ReactNode, useState } from 'react'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog, type Precondition } from '@/components/ui/confirm-dialog'

export const TOTP_PATTERN = /^\d{6}$/

/** Campo "Código do autenticador" (INT-11, Telas): 6 dígitos, teclado numérico e preenchimento do código de uso único. */
export function TotpInput({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  return (
    <label className="block space-y-1 text-sm">
      <span className="font-medium">Código do autenticador</span>
      <input value={value} onChange={(e) => onChange(e.target.value.replace(/\D/g, '').slice(0, 6))} inputMode="numeric" autoComplete="one-time-code" maxLength={6}
        placeholder="6 números" className={`${inputClass} tabular-nums`} />
    </label>
  )
}

export interface ActionInput {
  totpCode: string | null
  reason: string | null
}

interface ActionDialogProps {
  verb: string
  done: string
  title: string
  description?: ReactNode
  destructive?: boolean
  /** Pede o código do autenticador (CA 14). */
  totp: boolean
  /** "reason": motivo obrigatório; "note": observação obrigatória (Promover a Homologado, item do checklist). Até 300 caracteres. */
  reason?: 'none' | 'reason' | 'note'
  trigger?: ReactNode
  open?: boolean
  onOpenChange?: (open: boolean) => void
  extra?: ReactNode
  onConfirm: (input: ActionInput) => Promise<unknown>
}

/**
 * Diálogo de ação do aplicativo parceiro: o verbo, o motivo quando a regra pede e o 2FA. Código errado mostra a mensagem do servidor e mantém o diálogo
 * aberto com o resto preenchido (o ConfirmDialog não fecha no erro); o código é limpo a cada abertura.
 */
export function ActionDialog({ verb, done, title, description, destructive, totp, reason = 'none', trigger, open, onOpenChange, extra, onConfirm }: ActionDialogProps) {
  const [code, setCode] = useState('')
  const [text, setText] = useState('')
  const label = reason === 'note' ? 'Observação (o que foi conferido)' : 'Motivo'
  const preconditions: Precondition[] = [
    ...(reason !== 'none' ? [{ ok: text.trim().length > 0 && text.length <= 300, text: reason === 'note' ? 'Escreva a observação.' : 'Escreva o motivo.' }] : []),
    ...(totp ? [{ ok: TOTP_PATTERN.test(code), text: 'Informe os 6 números do autenticador.' }] : []),
  ]
  return (
    <ConfirmDialog
      verb={verb}
      done={done}
      title={title}
      description={description}
      destructive={destructive}
      trigger={trigger}
      open={open}
      onOpenChange={onOpenChange}
      onOpen={() => { setCode(''); setText('') }}
      preconditions={preconditions}
      onConfirm={async () => {
        try {
          await onConfirm({ totpCode: totp ? code : null, reason: reason !== 'none' ? text.trim() : null })
        } finally {
          setCode('')
        }
      }}
    >
      {extra}
      {reason !== 'none' ? (
        <label className="block space-y-1 text-sm">
          <span className="font-medium">{label}</span>
          <textarea value={text} onChange={(e) => setText(e.target.value)} maxLength={300} rows={3} className={inputClass} />
        </label>
      ) : null}
      {totp ? <TotpInput value={code} onChange={setCode} /> : null}
    </ConfirmDialog>
  )
}
