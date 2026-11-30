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
import { DocumentTermsTab } from './DocumentTermsTab'
import { TERMS_COPY } from './terms-copy'

type Saved = { onSaved?: () => Promise<void> | void }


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
