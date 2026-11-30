import {
  getGetAmendmentTermsQueryKey,
  getGetInstallationTermsQueryKey,
  getGetMaintenanceOrderTermsQueryKey,
  getGetPurchaseOrderTermsQueryKey,
  getGetRfqTermsQueryKey,
  getGetSalesOrderTermsQueryKey,
  previewAmendmentTerms,
  previewInstallationTerms,
  previewMaintenanceOrderTerms,
  previewPurchaseOrderTerms,
  previewRfqTerms,
  previewSalesOrderTerms,
  updateAmendmentTerms,
  updateInstallationTerms,
  updateMaintenanceOrderTerms,
  updatePurchaseOrderTerms,
  updateRfqTerms,
  updateSalesOrderTerms,
  useGetAmendmentTerms,
  useGetInstallationTerms,
  useGetMaintenanceOrderTerms,
  useGetPurchaseOrderTerms,
  useGetRfqTerms,
  useGetSalesOrderTerms,
} from '@/api/generated/bemaqui'
import { DocumentTermsTab, type DocumentTermsCopy } from './DocumentTermsTab'

type Saved = { onSaved?: () => Promise<void> | void }

/** Textos de cada documento (COM-10b): onde o texto sai e quando congela. */
export const TERMS_COPY = {
  amendment: { document: 'aditivo', where: 'Sai no PDF do aditivo, antes da aprovação.', freezesAt: 'na aprovação', readOnlyReason: 'Os termos só mudam no aditivo em rascunho.' },
  salesOrder: { document: 'pedido', where: 'Fica guardado no pedido (o pedido de venda ainda não tem PDF).', freezesAt: 'na confirmação', readOnlyReason: 'Os termos só mudam no pedido em rascunho.' },
  purchaseOrder: { document: 'pedido', where: 'Sai no PDF do pedido enviado ao fornecedor.', freezesAt: 'na aprovação', readOnlyReason: 'Os termos só mudam no rascunho que ainda não foi aprovado.' },
  rfq: { document: 'cotação', where: 'Sai no pedido de cotação de cada fornecedor (o mesmo texto para todos).', freezesAt: 'na primeira resposta', readOnlyReason: 'Os termos só mudam na cotação aberta, antes da primeira resposta.' },
  installation: { document: 'OS', where: 'Sai no PDF da OS, antes das assinaturas.', freezesAt: 'no início da OS', readOnlyReason: 'Os termos só mudam na OS aberta, antes de iniciar.' },
  maintenance: { document: 'OS', where: 'Sai no PDF da OS, antes das assinaturas.', freezesAt: 'no início da OS', readOnlyReason: 'Os termos só mudam na OS aberta, antes de iniciar.' },
} satisfies Record<string, DocumentTermsCopy>

export function AmendmentTermsSection({ contractId, amendmentId, onSaved }: { contractId: string; amendmentId: string } & Saved) {
  return <DocumentTermsTab query={useGetAmendmentTerms(contractId, amendmentId)} queryKey={getGetAmendmentTermsQueryKey(contractId, amendmentId)}
    save={(input) => updateAmendmentTerms(contractId, amendmentId, input)} preview={(text) => previewAmendmentTerms(contractId, amendmentId, { text })}
    previewKey={['amendment-terms-preview', amendmentId]} copy={TERMS_COPY.amendment} onSaved={onSaved} />
}

export function SalesOrderTermsTab({ orderId, onSaved }: { orderId: string } & Saved) {
  return <DocumentTermsTab query={useGetSalesOrderTerms(orderId)} queryKey={getGetSalesOrderTermsQueryKey(orderId)}
    save={(input) => updateSalesOrderTerms(orderId, input)} preview={(text) => previewSalesOrderTerms(orderId, { text })}
    previewKey={['sales-order-terms-preview', orderId]} copy={TERMS_COPY.salesOrder} onSaved={onSaved} />
}

export function PurchaseOrderTermsTab({ orderId, onSaved }: { orderId: string } & Saved) {
  return <DocumentTermsTab query={useGetPurchaseOrderTerms(orderId)} queryKey={getGetPurchaseOrderTermsQueryKey(orderId)}
    save={(input) => updatePurchaseOrderTerms(orderId, input)} preview={(text) => previewPurchaseOrderTerms(orderId, { text })}
    previewKey={['purchase-order-terms-preview', orderId]} copy={TERMS_COPY.purchaseOrder} onSaved={onSaved} />
}

export function RfqTermsTab({ rfqId, onSaved }: { rfqId: string } & Saved) {
  return <DocumentTermsTab query={useGetRfqTerms(rfqId)} queryKey={getGetRfqTermsQueryKey(rfqId)}
    save={(input) => updateRfqTerms(rfqId, input)} preview={(text) => previewRfqTerms(rfqId, { text })}
    previewKey={['rfq-terms-preview', rfqId]} copy={TERMS_COPY.rfq} onSaved={onSaved} />
}

export function InstallationTermsTab({ orderId, onSaved }: { orderId: string } & Saved) {
  return <DocumentTermsTab query={useGetInstallationTerms(orderId)} queryKey={getGetInstallationTermsQueryKey(orderId)}
    save={(input) => updateInstallationTerms(orderId, input)} preview={(text) => previewInstallationTerms(orderId, { text })}
    previewKey={['installation-terms-preview', orderId]} copy={TERMS_COPY.installation} onSaved={onSaved} />
}

export function MaintenanceOrderTermsTab({ orderId, onSaved }: { orderId: string } & Saved) {
  return <DocumentTermsTab query={useGetMaintenanceOrderTerms(orderId)} queryKey={getGetMaintenanceOrderTermsQueryKey(orderId)}
    save={(input) => updateMaintenanceOrderTerms(orderId, input)} preview={(text) => previewMaintenanceOrderTerms(orderId, { text })}
    previewKey={['maintenance-order-terms-preview', orderId]} copy={TERMS_COPY.maintenance} onSaved={onSaved} />
}
