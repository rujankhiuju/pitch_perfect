import Dexie, { type Table } from 'dexie';

export interface LocalProduct {
  id: string;
  sku: string;
  name: string;
  barcode: string | null;
  categoryId: string | null;
  unitName: string;
  salePrice: number;
  purchasePrice: number;
  vatRate: number;
  isActive: boolean;
  trackStock: boolean;
  updatedAt: string;
}

export interface LocalCategory {
  id: string;
  name: string;
  updatedAt: string;
}

export interface LocalWarehouse {
  id: string;
  branchId: string;
  name: string;
  isDefault: boolean;
  isActive: boolean;
  updatedAt: string;
}

export interface LocalNumberBlock {
  blockId: string;
  branchId: string;
  series: string;
  fiscalYear: string;
  numbers: string[];
  nextIndex: number;
  startSequence: number;
  endSequence: number;
  expiresAtUtc: string;
  createdAt: string;
}

export interface OfflineInvoicePayload {
  branchId: string | null;
  series: string | null;
  documentNumber: string | null;
  occurredAtUtc: string | null;
  customerId: string | null;
  warehouseId: string | null;
  lines: {
    productId: string | null;
    description: string;
    quantity: number;
    unitPrice: number;
    discountAmount: number;
    vatRate: number;
    unitName: string | null;
    sku: string | null;
  }[];
  payments: { method: string; amount: number; reference: string | null }[];
  notes: string | null;
  idempotencyKey: string | null;
  source: string;
  deviceId: string | null;
  allowOversell: boolean;
  preferInclusivePricing: boolean;
  numberBlockId?: string | null;
  priceOverrideAuthorized: boolean;
}

export type LocalSaleStatus = 'pending' | 'failed' | 'accepted' | 'replayed';

export interface PendingSaleRow {
  idempotencyKey: string;
  createdAt: string;
  updatedAt: string;
  status: LocalSaleStatus;
  invoice: OfflineInvoicePayload;
  documentNumber: string;
  branchId: string;
  deviceId: string;
  totalAmount: number;
  serverInvoiceId?: string | null;
  errorCode?: string | null;
  errorMessage?: string | null;
  flaggedForReview?: boolean;
  reviewReasons?: string[];
  attempts: number;
}

export interface MetaRow {
  key: string;
  value: string;
}

export class ImsOfflineDb extends Dexie {
  products!: Table<LocalProduct, string>;
  categories!: Table<LocalCategory, string>;
  warehouses!: Table<LocalWarehouse, string>;
  numberBlocks!: Table<LocalNumberBlock, string>;
  pendingSales!: Table<PendingSaleRow, string>;
  meta!: Table<MetaRow, string>;

  constructor() {
    super('ims-offline');
    this.version(1).stores({
      products: 'id, sku, name, updatedAt',
      categories: 'id, updatedAt',
      warehouses: 'id, branchId, updatedAt',
      numberBlocks: 'blockId, expiresAtUtc, series',
      pendingSales: 'idempotencyKey, status, createdAt',
      meta: 'key'
    });
  }
}

export const offlineDb = new ImsOfflineDb();

export async function getMeta(key: string): Promise<string | null> {
  const row = await offlineDb.meta.get(key);
  return row?.value ?? null;
}

export async function setMeta(key: string, value: string): Promise<void> {
  await offlineDb.meta.put({ key, value });
}
