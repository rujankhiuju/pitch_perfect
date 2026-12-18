import { api, unwrap } from '../api/client';
import type {
  AllocateNumberBlockInput,
  ReservedNumberBlock,
  SyncPullRequest,
  SyncPullResponse,
  SyncPushRequest,
  SyncPushItemResult
} from '../api/types';
import { num } from '../lib/format';
import { toApiError } from '../lib/errors';
import {
  getMeta,
  offlineDb,
  setMeta,
  type LocalCategory,
  type LocalNumberBlock,
  type LocalProduct,
  type LocalWarehouse,
  type OfflineInvoicePayload,
  type PendingSaleRow
} from './db';

export interface SyncSummary {
  ok: boolean;
  pushed: number;
  accepted: number;
  replayed: number;
  failed: number;
  products: number;
  categories: number;
  warehouses: number;
  error?: string;
}

export interface ActiveBlockInfo extends LocalNumberBlock {
  remaining: number;
  expired: boolean;
}

export async function listBlocks(branchId?: string | null, series?: string | null): Promise<ActiveBlockInfo[]> {
  const now = Date.now();
  const rows = await offlineDb.numberBlocks.toArray();
  return rows
    .filter((b) => (!branchId || b.branchId === branchId) && (!series || b.series === series))
    .sort((a, b) => b.createdAt.localeCompare(a.createdAt))
    .map((b) => ({
      ...b,
      remaining: Math.max(0, b.numbers.length - b.nextIndex),
      expired: new Date(b.expiresAtUtc).getTime() <= now
    }));
}

async function findReusableBlock(branchId: string, series: string): Promise<LocalNumberBlock | null> {
  const now = Date.now();
  const rows = await offlineDb.numberBlocks.where('series').equals(series).toArray();
  const candidates = rows
    .filter((b) => b.branchId === branchId)
    .filter((b) => new Date(b.expiresAtUtc).getTime() > now + 5 * 60 * 1000)
    .filter((b) => b.nextIndex < b.numbers.length)
    // Consume the earliest-expiring usable block first.
    .sort((a, b) => a.expiresAtUtc.localeCompare(b.expiresAtUtc));
  return candidates[0] ?? null;
}

export async function ensureActiveBlock(
  branchId: string,
  series: string,
  options: { count?: number; ttlHours?: number; force?: boolean } = {}
): Promise<LocalNumberBlock | null> {
  if (!options.force) {
    const existing = await findReusableBlock(branchId, series);
    if (existing) return existing;
  }
  const body: AllocateNumberBlockInput = {
    branchId,
    series,
    count: options.count ?? 50,
    ttlHours: options.ttlHours ?? 24
  };
  try {
    const result = await api.POST('/api/v1/sync/number-blocks', { body });
    const block: ReservedNumberBlock = unwrap(result);
    const row: LocalNumberBlock = {
      blockId: block.blockId,
      branchId: block.branchId,
      series: block.series,
      fiscalYear: block.fiscalYear,
      numbers: block.numbers,
      nextIndex: 0,
      startSequence: num(block.startSequence),
      endSequence: num(block.endSequence),
      expiresAtUtc: block.expiresAtUtc,
      createdAt: new Date().toISOString()
    };
    await offlineDb.numberBlocks.put(row);
    return row;
  } catch {
    return null;
  }
}

export interface ConsumedNumber {
  block: LocalNumberBlock;
  documentNumber: string;
  fiscalYear: string;
  remaining: number;
}

export async function consumeNextNumber(branchId: string, series: string): Promise<ConsumedNumber | null> {
  return offlineDb.transaction('rw', offlineDb.numberBlocks, async () => {
    const block = await findReusableBlock(branchId, series);
    if (!block) return null;
    const index = block.nextIndex;
    const documentNumber = block.numbers[index];
    if (!documentNumber) return null;
    const updated: LocalNumberBlock = { ...block, nextIndex: index + 1 };
    await offlineDb.numberBlocks.put(updated);
    return {
      block: updated,
      documentNumber,
      fiscalYear: updated.fiscalYear,
      remaining: updated.numbers.length - updated.nextIndex
    };
  });
}

export async function savePendingSale(payload: OfflineInvoicePayload, documentNumber: string, branchId: string, deviceId: string, totalAmount: number): Promise<PendingSaleRow> {
  const now = new Date().toISOString();
  const row: PendingSaleRow = {
    idempotencyKey: payload.idempotencyKey ?? crypto.randomUUID(),
    createdAt: now,
    updatedAt: now,
    status: 'pending',
    invoice: payload,
    documentNumber,
    branchId,
    deviceId,
    totalAmount,
    attempts: 0
  };
  row.invoice = { ...payload, idempotencyKey: row.idempotencyKey, deviceId };
  await offlineDb.pendingSales.put(row);
  return row;
}

export async function listPendingSales(): Promise<PendingSaleRow[]> {
  const rows = await offlineDb.pendingSales.toArray();
  return rows.sort((a, b) => b.createdAt.localeCompare(a.createdAt));
}

export async function pendingSalesCount(): Promise<number> {
  return offlineDb.pendingSales.where('status').anyOf('pending', 'failed').count();
}

function applyPushResult(row: PendingSaleRow, result: SyncPushItemResult): PendingSaleRow {
  const now = new Date().toISOString();
  if (result.status === 'accepted' || result.status === 'replayed') {
    return {
      ...row,
      status: result.status,
      serverInvoiceId: result.invoiceId ?? row.serverInvoiceId,
      flaggedForReview: result.flaggedForReview,
      reviewReasons: result.reviewReasons,
      errorCode: null,
      errorMessage: null,
      attempts: row.attempts + 1,
      updatedAt: now
    };
  }
  return {
    ...row,
    status: 'failed',
    errorCode: result.errorCode ?? 'sync_failed',
    errorMessage: result.errorMessage ?? 'The server rejected this sale.',
    attempts: row.attempts + 1,
    updatedAt: now
  };
}

export async function pushPendingSales(deviceId: string): Promise<{ ok: boolean; accepted: number; replayed: number; failed: number; pushed: number; error?: string }> {
  const summary = { ok: true, accepted: 0, replayed: 0, failed: 0, pushed: 0, error: undefined as string | undefined };
  const pending = (await listPendingSales()).filter((r) => r.status === 'pending');
  if (pending.length === 0) return summary;

  const chunkSize = 25;
  for (let offset = 0; offset < pending.length; offset += chunkSize) {
    const chunk = pending.slice(offset, offset + chunkSize);
    try {
      const body: SyncPushRequest = {
        deviceId,
        items: chunk.map((row) => ({ idempotencyKey: row.idempotencyKey, invoice: row.invoice }))
      };
      const result = await api.POST('/api/v1/sync/push', { body: body as never });
      const data = unwrap(result);
      summary.pushed += chunk.length;
      const byIndex = new Map<number, SyncPushItemResult>();
      data.results.forEach((r, i) => byIndex.set(Number(r.index ?? i), r));
      for (let i = 0; i < chunk.length; i++) {
        const row = chunk[i];
        const res = byIndex.get(i) ?? {
          index: i,
          idempotencyKey: row.idempotencyKey,
          status: 'failed',
          invoiceId: null,
          documentNumber: null,
          alreadyExisted: false,
          flaggedForReview: false,
          reviewReasons: [],
          errorCode: 'missing_result',
          errorMessage: 'The server did not return a result for this item.'
        };
        const updated = applyPushResult(row, res);
        await offlineDb.pendingSales.put(updated);
        if (updated.status === 'accepted') summary.accepted++;
        else if (updated.status === 'replayed') summary.replayed++;
        else summary.failed++;
      }
    } catch (error) {
      const apiError = error instanceof Error && 'status' in error ? toApiError(error) : toApiError(error, 0);
      summary.ok = false;
      summary.error = apiError.message;
      break;
    }
  }
  return summary;
}

export async function retryLocalSale(idempotencyKey: string, deviceId: string) {
  const row = await offlineDb.pendingSales.get(idempotencyKey);
  if (row) {
    await offlineDb.pendingSales.put({ ...row, status: 'pending', errorCode: null, errorMessage: null, updatedAt: new Date().toISOString() });
  }
  return pushPendingSales(deviceId);
}

export async function markLocalSaleAccepted(idempotencyKey: string, result: SyncPushItemResult): Promise<void> {
  const row = await offlineDb.pendingSales.get(idempotencyKey);
  if (!row) return;
  const updated = applyPushResult({ ...row, status: 'pending' }, result);
  await offlineDb.pendingSales.put(updated);
}

export async function discardLocalSale(idempotencyKey: string): Promise<void> {
  const row = await offlineDb.pendingSales.get(idempotencyKey);
  if (row?.status === 'failed') await offlineDb.pendingSales.delete(idempotencyKey);
}

export async function pullChanges(): Promise<{ products: number; categories: number; warehouses: number; pages: number }> {
  let cursor = await getMeta('pull.cursor');
  let totalProducts = 0;
  let totalCategories = 0;
  let totalWarehouses = 0;
  let pages = 0;
  const seenCursors = new Set<string>();

  for (let i = 0; i < 500; i++) {
    const body: SyncPullRequest = { cursor: cursor ?? null, limit: 100 };
    const result = await api.POST('/api/v1/sync/pull', { body: body as never });
    const data: SyncPullResponse = unwrap(result);
    pages++;

    const products: LocalProduct[] = data.products.map((p) => ({
      id: p.id,
      sku: p.sku,
      name: p.name,
      barcode: p.barcode ?? null,
      categoryId: p.categoryId ?? null,
      unitName: p.unitName,
      salePrice: num(p.salePrice),
      purchasePrice: num(p.purchasePrice),
      vatRate: num(p.vatRate),
      isActive: p.isActive,
      trackStock: p.trackStock,
      updatedAt: p.updatedAt
    }));
    const categories: LocalCategory[] = data.categories.map((c) => ({
      id: c.id,
      name: c.name,
      updatedAt: c.updatedAt
    }));
    const warehouses: LocalWarehouse[] = data.warehouses.map((w) => ({
      id: w.id,
      branchId: w.branchId,
      name: w.name,
      isDefault: w.isDefault,
      isActive: w.isActive,
      updatedAt: w.updatedAt
    }));

    await offlineDb.transaction('rw', offlineDb.products, offlineDb.categories, offlineDb.warehouses, async () => {
      if (products.length > 0) await offlineDb.products.bulkPut(products);
      if (categories.length > 0) await offlineDb.categories.bulkPut(categories);
      if (warehouses.length > 0) await offlineDb.warehouses.bulkPut(warehouses);
    });
    totalProducts += products.length;
    totalCategories += categories.length;
    totalWarehouses += warehouses.length;

    if (data.store) await setMeta('store.snapshot', JSON.stringify(data.store));
    await setMeta('pull.lastSyncAt', data.serverTimeUtc ?? new Date().toISOString());
    if (data.nextCursor) {
      cursor = data.nextCursor;
      await setMeta('pull.cursor', data.nextCursor);
    }
    if (!data.hasMore || !data.nextCursor) break;
    if (seenCursors.has(data.nextCursor)) break;
    seenCursors.add(data.nextCursor);
  }

  return { products: totalProducts, categories: totalCategories, warehouses: totalWarehouses, pages };
}

export async function fullSync(deviceId: string): Promise<SyncSummary> {
  const empty = { products: 0, categories: 0, warehouses: 0 };
  if (!navigator.onLine) {
    return { ok: false, pushed: 0, accepted: 0, replayed: 0, failed: 0, ...empty, error: 'offline' };
  }
  const push = await pushPendingSales(deviceId);
  let pull: { products: number; categories: number; warehouses: number } = empty;
  let pullError: string | undefined;
  try {
    pull = await pullChanges();
  } catch (error) {
    pullError = toApiError(error).message;
  }
  return {
    ok: push.ok && !pullError,
    pushed: push.pushed,
    accepted: push.accepted,
    replayed: push.replayed,
    failed: push.failed,
    ...pull,
    error: push.error ?? pullError
  };
}

export async function cancelExpiredBlocksOnServer(): Promise<void> {
  const result = await api.POST('/api/v1/sync/number-blocks/cancel-expired');
  unwrap(result);
  const now = Date.now();
  const expired = (await offlineDb.numberBlocks.toArray()).filter((b) => new Date(b.expiresAtUtc).getTime() <= now);
  await offlineDb.numberBlocks.bulkDelete(expired.map((b) => b.blockId));
}

export async function clearCachedCatalog(): Promise<void> {
  await offlineDb.products.clear();
  await offlineDb.categories.clear();
  await offlineDb.warehouses.clear();
  await offlineDb.meta.bulkDelete(['pull.cursor', 'pull.lastSyncAt', 'store.snapshot']);
}
