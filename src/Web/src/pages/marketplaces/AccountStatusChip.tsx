import { StatusChip } from '@/components/ui/status-chip'
import { accountLook } from './channels'

/** Chip de situação com ícone e texto (CA 19 e 21: nunca só cor). */
export function AccountStatusChip({ account }: { account: { status: string; channelReleased: boolean } }) {
  const { tone, label, Icon } = accountLook(account)
  return <StatusChip tone={tone}><Icon aria-hidden="true" className="size-3.5" />{label}</StatusChip>
}
