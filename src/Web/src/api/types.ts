import type { components } from './schema';

export type Schemas = components['schemas'];

export type LoginRequest = Schemas['LoginRequest'];
export type LoginResponse = Schemas['LoginResponse'];
export type MeResponse = Schemas['MeResponse'];
export type AuthUserDto = Schemas['AuthUserDto'];
export type StoreStateDto = Schemas['StoreStateDto'];
export type StoreIdentityDto = Schemas['StoreIdentityDto'];
export type StorePreferencesDto = Schemas['StorePreferencesDto'];
export type StoreIdentity = Schemas['StoreIdentity'];
export type StoreSnapshot = Schemas['StoreSnapshot'];
export type IdentityInput = Schemas['IdentityInput'];
export type PreferencesInput = Schemas['PreferencesInput'];
export type DefaultsInput = Schemas['DefaultsInput'];
export type CompleteSetupRequest = Schemas['CompleteSetupRequest'];
export type UpdateSettingsRequest = Schemas['UpdateSettingsRequest'];
export type CbmsCredentialInput = Schemas['CbmsCredentialInput'];
export type CbmsCredentialStatusDto = Schemas['CbmsCredentialStatusDto'];
export type ReauthResponse = Schemas['ReauthResponse'];
export type VerifyPinRequest = Schemas['VerifyPinRequest'];

export type ProductDto = Schemas['ProductDto'];
export type UpsertProductRequest = Schemas['UpsertProductRequest'];
export type PagedProductsDto = Schemas['PagedProductsDto'];
export type CategoryDto = Schemas['CategoryDto'];
export type CategoryRequest = Schemas['CategoryRequest'];
export type WarehouseDto = Schemas['WarehouseDto'];
export type WarehouseRequest = Schemas['WarehouseRequest'];
export type WarehouseUpdateRequest = Schemas['WarehouseUpdateRequest'];
export type StockBalanceDto = Schemas['StockBalanceDto'];
export type StockLedgerDto = Schemas['StockLedgerDto'];
export type PagedStockLedgerDto = Schemas['PagedStockLedgerDto'];
export type StockAdjustmentRequest = Schemas['StockAdjustmentRequest'];
export type StockAdjustmentResult = Schemas['StockAdjustmentResult'];

export type PostInvoiceInput = Schemas['PostInvoiceInput'];
export type InvoiceLineInput = Schemas['InvoiceLineInput'];
export type PaymentInput = Schemas['PaymentInput'];
export type PostedInvoiceResult = Schemas['PostedInvoiceResult'];
export type InvoiceSummaryDto = Schemas['InvoiceSummaryDto'];
export type InvoiceDetailDto = Schemas['InvoiceDetailDto'];
export type InvoiceLineDto = Schemas['InvoiceLineDto'];
export type PaymentDto = Schemas['PaymentDto'];
export type PagedInvoicesDto = Schemas['PagedInvoicesDto'];
export type ReceiptDto = Schemas['ReceiptDto'];
export type CustomerDto = Schemas['CustomerDto'];
export type UpsertCustomerRequest = Schemas['UpsertCustomerRequest'];
export type VoidInvoiceRequest = Schemas['VoidInvoiceRequest'];
export type PostCreditNoteInput = Schemas['PostCreditNoteInput'];
export type CreditNoteLineInput = Schemas['CreditNoteLineInput'];
export type PostedCreditNoteResult = Schemas['PostedCreditNoteResult'];
export type ChainVerificationResult = Schemas['ChainVerificationResult'];
export type CreditNoteDto = Schemas['CreditNoteDto'];

export type DashboardDto = Schemas['DashboardDto'];
export type SalesSummaryDto = Schemas['SalesSummaryDto'];
export type DailySalesDto = Schemas['DailySalesDto'];
export type NegativeStockDto = Schemas['NegativeStockDto'];

export type ReservedNumberBlock = Schemas['ReservedNumberBlock'];
export type AllocateNumberBlockInput = Schemas['AllocateNumberBlockInput'];
export type SyncPullRequest = Schemas['SyncPullRequest'];
export type SyncPullResponse = Schemas['SyncPullResponse'];
export type SyncPushRequest = Schemas['SyncPushRequest'];
export type SyncPushResponse = Schemas['SyncPushResponse'];
export type SyncPushItemResult = Schemas['SyncPushItemResult'];
export type OfflineSaleSyncItem = Schemas['OfflineSaleSyncItem'];
export type SyncFailedItemDto = Schemas['SyncFailedItemDto'];
export type PagedSyncFailedItemsDto = Schemas['PagedSyncFailedItemsDto'];
export type CatalogProductChange = Schemas['CatalogProductChange'];
export type CatalogCategoryChange = Schemas['CatalogCategoryChange'];
export type WarehouseChange = Schemas['WarehouseChange'];

export type BranchInfo = Schemas['BranchInfo'];
export type JournalEntryDto = Schemas['JournalEntryDto'];
export type TrialBalanceDto = Schemas['TrialBalanceDto'];

export type SyncFailedRowStatus = 'pending' | 'failed' | 'accepted' | 'replayed';
