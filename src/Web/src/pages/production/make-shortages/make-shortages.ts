import type { MakeShortageOrder } from '@/api/generated/model'

const quantity = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 4 })

/** Quantidade em falta, com até 4 casas (a quantidade do Estoque). */
export const quantityText = (value: number) => quantity.format(value)

/** "OS-2026-0001 (2)": a OS que precisa do item e quanto falta nela. */
export const orderSummary = (o: MakeShortageOrder) => `${o.orderNumber} (${quantityText(o.shortQty)})`
