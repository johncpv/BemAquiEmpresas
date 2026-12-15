import type { DocumentTermsCopy } from './DocumentTermsTab'

/** Textos de cada documento (COM-10b): onde o texto sai e quando congela. */
export const TERMS_COPY = {
  amendment: { document: 'aditivo', where: 'Sai no PDF do aditivo, antes da aprovação.', freezesAt: 'na aprovação', readOnlyReason: 'Os termos só mudam no aditivo em rascunho.' },
  salesOrder: { document: 'pedido', where: 'Fica guardado no pedido (o pedido de venda ainda não tem PDF).', freezesAt: 'na confirmação', readOnlyReason: 'Os termos só mudam no pedido em rascunho.' },
  purchaseOrder: { document: 'pedido', where: 'Sai no PDF do pedido enviado ao fornecedor.', freezesAt: 'na aprovação', readOnlyReason: 'Os termos só mudam no rascunho que ainda não foi aprovado.' },
  rfq: { document: 'cotação', where: 'Sai no pedido de cotação de cada fornecedor (o mesmo texto para todos).', freezesAt: 'no primeiro PDF ou na primeira resposta', readOnlyReason: 'Os termos só mudam na cotação aberta, antes do primeiro pedido de cotação em PDF e da primeira resposta.' },
  installation: { document: 'OS', where: 'Sai no PDF da OS, antes das assinaturas.', freezesAt: 'no primeiro PDF ou no início da OS', readOnlyReason: 'Os termos só mudam na OS aberta, antes de iniciar.' },
  maintenance: { document: 'OS', where: 'Sai no PDF da OS, antes das assinaturas.', freezesAt: 'no início da OS', readOnlyReason: 'Os termos só mudam na OS aberta, antes de iniciar.' },
} satisfies Record<string, DocumentTermsCopy>
