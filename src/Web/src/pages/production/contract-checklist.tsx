import { Dica } from '@/help/Dica'
import { CONTRACT_DICA, CONTRACT_DIFFERS, CONTRACT_SECTION } from './contract-checklist-rules'

/** Título do grupo: forma própria (marca "§" e texto), não só cor, com o número do memorial. */
export function ContractHeading({ memorial, large = false }: { memorial: string | null; large?: boolean }) {
  return (
    <h3 className={`mt-2 flex flex-wrap items-center gap-x-2 border-l-4 border-l-signal pl-2 font-bold ${large ? 'text-[18px]' : 'text-sm'}`}>
      <span aria-hidden="true">§</span>
      <span>{CONTRACT_SECTION}</span>
      {memorial ? <span className="font-normal text-muted-foreground">Memorial {memorial}</span> : null}
      <Dica nome={CONTRACT_SECTION} texto={CONTRACT_DICA} />
    </h3>
  )
}

/** Marca do item que difere do vendido (S-5): texto de aviso, sem depender de cor. */
export function ContractDiffers({ large = false }: { large?: boolean }) {
  return <span role="note" className={`ml-2 inline-flex items-center rounded-full border border-warn-soft bg-warn-soft px-2 py-0.5 font-medium text-warn-ink ${large ? 'text-base' : 'text-xs'}`}>{CONTRACT_DIFFERS}</span>
}
