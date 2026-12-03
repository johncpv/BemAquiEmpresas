import { useState } from 'react'
import { setUserProfessionalRegister } from '@/api/generated/bemaqui'
import type { UserRow } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Dica } from '@/help/Dica'

const field = 'w-full rounded-md border border-input bg-card px-3 py-2 text-sm aria-[invalid=true]:border-crit'

/** Registro profissional do usuário (CFG-03a, S-6): copiado para o memorial de cálculo que ele validar. Vazio tira o registro. */
export function UserRegisterDialog({ user, open, onOpenChange, onSaved }: { user: UserRow; open: boolean; onOpenChange: (open: boolean) => void; onSaved: () => Promise<void> }) {
  const [value, setValue] = useState(user.professionalRegister ?? '')
  const [problem, setProblem] = useState<string | undefined>()
  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} onOpen={() => { setValue(user.professionalRegister ?? ''); setProblem(undefined) }}
      verb="Salvar registro" done="Registro salvo" title={`Registro profissional de ${user.name || user.email}`}
      description="Vai para cada memorial de cálculo que a pessoa validar. Deixe vazio para tirar."
      preconditions={[{ ok: value.trim().length <= 40, text: 'O registro tem até 40 caracteres.' }]}
      onFieldErrors={(error: ApiError) => {
        const messages = error.fields.professionalRegister ?? error.fields.ProfessionalRegister
        if (!messages) return false
        setProblem(messages.join(' '))
        return true
      }}
      onConfirm={async () => { await setUserProfessionalRegister(user.id, { professionalRegister: value.trim() || null }); await onSaved() }}>
      <label className="block space-y-1 text-sm font-medium">
        <span>Registro profissional<Dica nome="Registro profissional" texto="O registro no conselho de classe de quem valida memoriais (ex.: CREA-SC 123456/D). Fica gravado no memorial validado." /></span>
        <input value={value} maxLength={40} onChange={(e) => setValue(e.target.value)} aria-invalid={!!problem} className={field} placeholder="Ex.: CREA-SC 123456/D" />
        {problem ? <span role="alert" className="text-xs text-crit-ink">{problem}</span> : null}
      </label>
    </ConfirmDialog>
  )
}
