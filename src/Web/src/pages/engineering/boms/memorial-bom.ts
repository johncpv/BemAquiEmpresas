import type { BomConfigurationOffer, BomMemorialLink, BomMemorialOrigin, ContractSnapshot, SnapshotConfiguration } from '@/api/generated/model'
import { formatInstantDate } from '@/lib/format'

/** Textos das dicas da BOM pelo memorial (CFG-04a, Telas e estados). */
export const MEMORIAL_BOM_DICAS = {
  criar: 'A BOM nasce em rascunho com as linhas do memorial de cálculo validado deste item: item, quantidade por unidade, unidade e perda. Confira, ajuste o que precisar e libere como sempre.',
  ajuste: 'Linha que o responsável técnico trocou, incluiu ou alterou ao validar o memorial. O motivo dele está na observação.',
  maisNova: 'O memorial foi revisado e validado depois que esta BOM foi criada. A BOM liberada nunca muda sozinha: você escolhe se revisa a BOM pelo memorial novo. No rascunho, atualizar troca as linhas pelas do memorial.',
  vendido: 'Uma resposta que muda o que foi vendido (medida, acabamento, opção) mudou numa revisão do memorial feita depois do contrato. O contrato não muda sozinho: combine com o comercial.',
}

/** "Criar pelo memorial CFG-2026-0001 (rev. 1)". */
export const memorialAction = (offer: Pick<BomConfigurationOffer, 'number' | 'revision'>) => `Criar pelo memorial ${offer.number} (rev. ${offer.revision})`

/** "Criada do memorial CFG-…, rev. N" (faixa do rascunho, CA 6). */
export const createdFrom = (origin: Pick<BomMemorialOrigin, 'number' | 'revision'>) => `Criada do memorial ${origin.number}, rev. ${origin.revision}`

/** "Do memorial CFG-…, rev. N, validado por {nome} em {data}" (detalhe da BOM, CA 19). */
export function originText(origin: BomMemorialOrigin): string {
  const by = origin.validatedByName ? `, validado por ${origin.validatedByName}` : ''
  const at = origin.validatedAt ? ` em ${formatInstantDate(origin.validatedAt)}` : ''
  return `Do memorial ${origin.number}, rev. ${origin.revision}${by}${at}`
}

/** O memorial vendido do item da OS, pelo snapshot do contrato: o item do contrato de mesma sequência que o item do projeto. */
export function soldMemorial(snapshot: ContractSnapshot | null | undefined, sequence: number | null | undefined): SnapshotConfiguration | null {
  if (!snapshot || sequence === null || sequence === undefined) return null
  return snapshot.items.find((i) => i.sequence === sequence)?.configuration ?? null
}

/**
 * Memorial vigente × vendido (CA 12, S-5), composto na tela: diferem quando a raiz, a revisão ou o hash validado não batem. Sem o vendido (contrato antigo,
 * sem acesso ao projeto ou item sem memorial no contrato), não há aviso.
 */
export function soldDiffers(offer: Pick<BomConfigurationOffer, 'rootId' | 'revision' | 'validatedHash'>, sold: SnapshotConfiguration | null): string | null {
  if (!sold) return null
  const same = sold.rootId === offer.rootId && sold.revision === offer.revision && (sold.validatedHash ?? null) === offer.validatedHash
  return same ? null : `O memorial validado é diferente do que foi vendido (vendido: rev. ${sold.revision}; vigente: rev. ${offer.revision})`
}

/** Linhas da especificação lado a lado (vendido × vigente), pelo rótulo, na ordem do vendido e depois as novas. */
export function specSideBySide(sold: { label: string; value: string; unit?: string | null }[], current: { label: string; value: string; unit?: string | null }[]) {
  const text = (l?: { value: string; unit?: string | null }) => (l ? `${l.value}${l.unit ? ` ${l.unit}` : ''}` : '—')
  const labels = [...sold.map((l) => l.label), ...current.map((l) => l.label).filter((l) => !sold.some((s) => s.label === l))]
  return labels.map((label) => {
    const before = text(sold.find((l) => l.label === label))
    const after = text(current.find((l) => l.label === label))
    return { label, before, after, changed: before !== after }
  })
}

/** Quais ações do memorial aparecem na aba (CA 5, 9, 17): criar sem BOM; copiar dentro do rascunho; nenhuma com a OS encerrada ou sem permissão. */
export function memorialActions(offer: BomConfigurationOffer | null | undefined, state: { hasDraft: boolean; hasReleased: boolean; closed: boolean; canCreate: boolean; canEdit: boolean }) {
  if (!offer || state.closed) return { create: false, copy: false }
  return { create: !state.hasDraft && !state.hasReleased && state.canCreate && !offer.overLimit, copy: state.hasDraft && state.canEdit && !offer.overLimit }
}

/** Texto do atalho (CA 20): a OS sem BOM é o próximo passo ("Criar a BOM da OS …"); com BOM, leva a ela, dizendo se veio deste memorial. */
export function bomLinkLabel(link: Pick<BomMemorialLink, 'orderNumber' | 'situation' | 'revision' | 'copiedFromConfigurationId'>, configurationId: string): string {
  if (link.situation === 'None') return `Criar a BOM da OS ${link.orderNumber}`
  const state = link.situation === 'Released' ? 'liberada' : 'em rascunho'
  const from = link.copiedFromConfigurationId === configurationId ? ', deste memorial' : ''
  return `BOM da OS ${link.orderNumber} (rev. ${link.revision ?? 0}, ${state}${from})`
}
