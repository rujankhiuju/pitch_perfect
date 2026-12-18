import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, unwrap } from '../api/client';
import type { CategoryDto, ProductDto, StockAdjustmentRequest, UpsertProductRequest } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { Modal } from '../components/Modal';
import { ReauthModal } from '../components/ReauthModal';
import { useToast } from '../components/Toast';
import { errorText } from '../i18n/errorText';
import { formatDateTime, formatMoney, formatQty, num } from '../lib/format';

interface ProductFormState {
  sku: string;
  name: string;
  barcode: string;
  categoryId: string;
  unitName: string;
  salePrice: string;
  purchasePrice: string;
  vatRate: string;
  isActive: boolean;
  trackStock: boolean;
}

export function ProductsPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const { session, hasPermission } = useAuth();
  const canManage = hasPermission('catalog.manage');
  const canAdjust = hasPermission('inventory.adjust');
  const canReadInventory = hasPermission('inventory.read');

  const [search, setSearch] = useState('');
  const [categoryId, setCategoryId] = useState('');
  const [activeOnly, setActiveOnly] = useState(false);
  const [page, setPage] = useState(1);
  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState<ProductDto | null>(null);
  const [form, setForm] = useState<ProductFormState>(() => emptyProductForm(String(session?.store.preferences.defaultVatRate ?? 0)));
  const [formError, setFormError] = useState<string | null>(null);
  const [newCategory, setNewCategory] = useState('');
  const [editingCategoryId, setEditingCategoryId] = useState<string | null>(null);
  const [editingCategoryName, setEditingCategoryName] = useState('');
  const [balanceWarehouseId, setBalanceWarehouseId] = useState('');
  const [adjustProduct, setAdjustProduct] = useState<{ id: string; name: string } | null>(null);
  const [adjustWarehouseId, setAdjustWarehouseId] = useState('');
  const [adjustQty, setAdjustQty] = useState('');
  const [adjustCost, setAdjustCost] = useState('0');
  const [adjustReason, setAdjustReason] = useState('');
  const [adjustError, setAdjustError] = useState<string | null>(null);
  const [pendingAdjust, setPendingAdjust] = useState<StockAdjustmentRequest | null>(null);

  const productsQuery = useQuery({
    queryKey: ['products', { search, categoryId, activeOnly, page }],
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/products', {
          params: {
            query: {
              search: search.trim() || undefined,
              categoryId: categoryId || undefined,
              activeOnly,
              page,
              pageSize: 20
            }
          }
        })
      )
  });

  const categoriesQuery = useQuery({
    queryKey: ['categories'],
    queryFn: async () => unwrap(await api.GET('/api/v1/categories'))
  });

  const warehousesQuery = useQuery({
    queryKey: ['warehouses'],
    queryFn: async () => unwrap(await api.GET('/api/v1/warehouses'))
  });

  const lookupQuery = useQuery({
    queryKey: ['products', 'lookup'],
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/products', { params: { query: { activeOnly: false, page: 1, pageSize: 200 } } }))
  });

  const balancesQuery = useQuery({
    queryKey: ['stock-balances', balanceWarehouseId],
    enabled: canReadInventory,
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/stock/balances', {
          params: { query: { warehouseId: balanceWarehouseId || undefined } }
        })
      )
  });

  const productNameById = useMemo(() => {
    const map = new Map<string, ProductDto>();
    for (const product of lookupQuery.data?.items ?? []) map.set(product.id, product);
    for (const product of productsQuery.data?.items ?? []) map.set(product.id, product);
    return map;
  }, [lookupQuery.data, productsQuery.data]);

  const invalidateProducts = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['products'] }),
      queryClient.invalidateQueries({ queryKey: ['categories'] }),
      queryClient.invalidateQueries({ queryKey: ['stock-balances'] })
    ]);
  };

  const saveProductMutation = useMutation({
    mutationFn: async (body: UpsertProductRequest) => {
      if (editing) {
        return unwrap(await api.PUT('/api/v1/products/{id}', { params: { path: { id: editing.id } }, body }));
      }
      return unwrap(await api.POST('/api/v1/products', { body }));
    },
    onSuccess: async () => {
      await invalidateProducts();
      setFormOpen(false);
      setEditing(null);
      setFormError(null);
      showToast(t('products.productSaved'), 'success');
    },
    onError: (error) => setFormError(errorText(error, t))
  });

  const deleteProductMutation = useMutation({
    mutationFn: async (id: string) => {
      const result = await api.DELETE('/api/v1/products/{id}', { params: { path: { id } } });
      if (!result.response.ok) throw result.error;
    },
    onSuccess: async () => {
      await invalidateProducts();
      showToast(t('products.deleted'), 'success');
    },
    onError: (error) => showToast(errorText(error, t), 'error')
  });

  const createCategoryMutation = useMutation({
    mutationFn: async (name: string) => unwrap(await api.POST('/api/v1/categories', { body: { name } })),
    onSuccess: async () => {
      setNewCategory('');
      await invalidateProducts();
      showToast(t('products.categorySaved'), 'success');
    },
    onError: (error) => showToast(errorText(error, t), 'error')
  });

  const renameCategoryMutation = useMutation({
    mutationFn: async ({ id, name }: { id: string; name: string }) =>
      unwrap(await api.PUT('/api/v1/categories/{id}', { params: { path: { id } }, body: { name } })),
    onSuccess: async () => {
      setEditingCategoryId(null);
      await invalidateProducts();
      showToast(t('products.categorySaved'), 'success');
    },
    onError: (error) => showToast(errorText(error, t), 'error')
  });

  const deleteCategoryMutation = useMutation({
    mutationFn: async (id: string) => {
      const result = await api.DELETE('/api/v1/categories/{id}', { params: { path: { id } } });
      if (!result.response.ok) throw result.error;
    },
    onSuccess: async () => {
      await invalidateProducts();
      showToast(t('products.deleted'), 'success');
    },
    onError: (error) => showToast(errorText(error, t), 'error')
  });

  const adjustMutation = useMutation({
    mutationFn: async ({ body, token }: { body: StockAdjustmentRequest; token: string }) =>
      unwrap(await api.POST('/api/v1/stock/adjustments', { body, headers: { 'X-Reauth-Token': token } })),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['stock-balances'] }),
        queryClient.invalidateQueries({ queryKey: ['products'] })
      ]);
      setPendingAdjust(null);
      closeAdjust();
      showToast(t('products.adjustDone'), 'success');
    },
    onError: (error) => {
      setPendingAdjust(null);
      setAdjustError(errorText(error, t));
    }
  });

  const openCreate = () => {
    setEditing(null);
    setForm(emptyProductForm(String(session?.store.preferences.defaultVatRate ?? 0)));
    setFormError(null);
    setFormOpen(true);
  };

  const openEdit = (product: ProductDto) => {
    setEditing(product);
    setForm({
      sku: product.sku,
      name: product.name,
      barcode: product.barcode ?? '',
      categoryId: product.categoryId ?? '',
      unitName: product.unitName,
      salePrice: String(num(product.salePrice)),
      purchasePrice: String(num(product.purchasePrice)),
      vatRate: String(num(product.vatRate)),
      isActive: product.isActive,
      trackStock: product.trackStock
    });
    setFormError(null);
    setFormOpen(true);
  };

  const submitProduct = (event: FormEvent) => {
    event.preventDefault();
    if (!form.sku.trim() || !form.name.trim() || !form.unitName.trim()) {
      setFormError(t('common.required'));
      return;
    }
    const salePrice = Number(form.salePrice);
    const purchasePrice = Number(form.purchasePrice);
    const vatRate = Number(form.vatRate);
    if (!Number.isFinite(salePrice) || salePrice < 0 || !Number.isFinite(purchasePrice) || purchasePrice < 0 || !Number.isFinite(vatRate) || vatRate < 0 || vatRate > 100) {
      setFormError(t('validation.vatRate'));
      return;
    }
    const body: UpsertProductRequest = {
      id: editing?.id ?? null,
      sku: form.sku.trim(),
      name: form.name.trim(),
      barcode: form.barcode.trim() || null,
      categoryId: form.categoryId || null,
      unitName: form.unitName.trim(),
      salePrice,
      purchasePrice,
      vatRate,
      isActive: form.isActive,
      trackStock: form.trackStock
    };
    saveProductMutation.mutate(body);
  };

  const openAdjust = (productId: string, productName: string) => {
    setAdjustProduct({ id: productId, name: productName });
    setAdjustWarehouseId(session?.store.defaultWarehouseId ?? warehousesQuery.data?.[0]?.id ?? '');
    setAdjustQty('');
    setAdjustCost('0');
    setAdjustReason('');
    setAdjustError(null);
    setPendingAdjust(null);
  };

  const closeAdjust = () => {
    setAdjustProduct(null);
    setAdjustError(null);
  };

  const submitAdjust = (event: FormEvent) => {
    event.preventDefault();
    if (!adjustProduct) return;
    const qty = Number(adjustQty);
    const cost = Number(adjustCost);
    if (!adjustWarehouseId) { setAdjustError(t('products.selectWarehouse')); return; }
    if (!Number.isFinite(qty) || qty === 0) { setAdjustError(t('pos.invalidQuantity')); return; }
    if (!Number.isFinite(cost) || cost < 0) { setAdjustError(t('pos.invalidPrice')); return; }
    if (!adjustReason.trim()) { setAdjustError(t('common.required')); return; }
    setAdjustError(null);
    setPendingAdjust({
      warehouseId: adjustWarehouseId,
      reason: adjustReason.trim(),
      notes: null,
      lines: [{ productId: adjustProduct.id, quantityChange: qty, unitCost: cost }]
    });
  };

  const categories = categoriesQuery.data ?? [];
  const products = productsQuery.data?.items ?? [];
  const totalPages = Math.max(1, num(productsQuery.data?.totalPages ?? 1));

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <h1>{t('products.title')}</h1>
          <p className="muted">{t('products.subtitle')}</p>
        </div>
        {canManage ? (
          <div className="page__actions">
            <button type="button" className="btn btn--primary" onClick={openCreate}>{t('products.addProduct')}</button>
          </div>
        ) : null}
      </header>

      <div className="products-layout">
        <div className="products-main">
          <section className="panel">
            <div className="filters">
              <input
                type="search"
                value={search}
                onChange={(e) => { setSearch(e.target.value); setPage(1); }}
                placeholder={t('products.searchPlaceholder')}
                aria-label={t('common.search')}
              />
              <select value={categoryId} onChange={(e) => { setCategoryId(e.target.value); setPage(1); }} aria-label={t('products.category')}>
                <option value="">{t('products.allCategories')}</option>
                {categories.map((category) => (
                  <option key={category.id} value={category.id}>{category.name}</option>
                ))}
              </select>
              <label className="checkbox-inline">
                <input type="checkbox" checked={activeOnly} onChange={(e) => { setActiveOnly(e.target.checked); setPage(1); }} />
                <span>{t('products.activeOnly')}</span>
              </label>
            </div>

            {productsQuery.isLoading ? (
              <div className="loading">{t('common.loading')}</div>
            ) : productsQuery.error ? (
              <div className="alert alert--error">{errorText(productsQuery.error, t)}</div>
            ) : products.length === 0 ? (
              <p className="muted">{t('products.noProducts')}</p>
            ) : (
              <>
                <div className="table-wrap">
                  <table className="table">
                    <thead>
                      <tr>
                        <th>{t('common.sku')}</th>
                        <th>{t('common.name')}</th>
                        <th>{t('products.category')}</th>
                        <th>{t('products.unit')}</th>
                        <th className="num">{t('products.salePrice')}</th>
                        <th className="num">{t('products.vatRate')}</th>
                        <th>{t('common.status')}</th>
                        <th>{t('common.actions')}</th>
                      </tr>
                    </thead>
                    <tbody>
                      {products.map((product) => (
                        <tr key={product.id}>
                          <td className="mono">{product.sku}</td>
                          <td>
                            <div>{product.name}</div>
                            {product.barcode ? <div className="muted small">{product.barcode}</div> : null}
                          </td>
                          <td>{product.categoryName ?? '-'}</td>
                          <td>{product.unitName}</td>
                          <td className="num">{formatMoney(product.salePrice, locale)}</td>
                          <td className="num">{num(product.vatRate)}%</td>
                          <td>
                            <span className={`pill ${product.isActive ? 'pill--success' : 'pill--muted'}`}>
                              {product.isActive ? t('products.isActive') : t('settings.inactive')}
                            </span>
                          </td>
                          <td>
                            <div className="row-actions">
                              {canManage ? (
                                <>
                                  <button type="button" className="btn btn--small btn--ghost" onClick={() => openEdit(product)}>{t('common.edit')}</button>
                                  <button
                                    type="button"
                                    className="btn btn--small btn--danger-ghost"
                                    onClick={() => {
                                      if (window.confirm(t('products.deleteProductConfirm', { name: product.name }))) {
                                        deleteProductMutation.mutate(product.id);
                                      }
                                    }}
                                  >
                                    {t('common.delete')}
                                  </button>
                                </>
                              ) : null}
                              {canAdjust ? (
                                <button type="button" className="btn btn--small btn--ghost" onClick={() => openAdjust(product.id, product.name)}>
                                  {t('products.adjustStock')}
                                </button>
                              ) : null}
                            </div>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                <div className="pagination">
                  <span className="muted small">
                    {t('common.pageSummary', { page: page, pages: Math.max(1, totalPages), total: productsQuery.data?.totalCount ?? products.length })}
                  </span>
                  <div className="pagination__buttons">
                    <button type="button" className="btn btn--small btn--secondary" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                      {t('common.previousPage')}
                    </button>
                    <button type="button" className="btn btn--small btn--secondary" disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)}>
                      {t('common.nextPage')}
                    </button>
                  </div>
                </div>
              </>
            )}
          </section>

          {canReadInventory ? (
            <section className="panel">
              <div className="panel__header panel__header--spread">
                <h2>{t('products.stockBalances')}</h2>
                <select value={balanceWarehouseId} onChange={(e) => setBalanceWarehouseId(e.target.value)} aria-label={t('products.warehouse')}>
                  <option value="">{t('products.allWarehouses')}</option>
                  {(warehousesQuery.data ?? []).map((warehouse) => (
                    <option key={warehouse.id} value={warehouse.id}>{warehouse.name}</option>
                  ))}
                </select>
              </div>
              {balancesQuery.isLoading ? (
                <div className="loading">{t('common.loading')}</div>
              ) : balancesQuery.error ? (
                <div className="alert alert--error">{errorText(balancesQuery.error, t)}</div>
              ) : (balancesQuery.data ?? []).length === 0 ? (
                <p className="muted">{t('products.noBalances')}</p>
              ) : (
                <div className="table-wrap">
                  <table className="table">
                    <thead>
                      <tr>
                        <th>{t('dashboard.product')}</th>
                        <th>{t('common.sku')}</th>
                        <th>{t('dashboard.warehouse')}</th>
                        <th className="num">{t('dashboard.balance')}</th>
                        <th>{t('common.date')}</th>
                        {canAdjust ? <th>{t('common.actions')}</th> : null}
                      </tr>
                    </thead>
                    <tbody>
                      {(balancesQuery.data ?? []).map((balance) => {
                        const product = productNameById.get(balance.productId);
                        return (
                          <tr key={`${balance.productId}-${balance.warehouseId}`}>
                            <td>{product?.name ?? balance.productId.slice(0, 8)}</td>
                            <td className="mono">{product?.sku ?? '-'}</td>
                            <td>{balance.warehouseName}</td>
                            <td className={`num ${num(balance.quantity) < 0 ? 'text-danger' : ''}`}>{formatQty(balance.quantity)}</td>
                            <td>{formatDateTime(balance.updatedAt, locale)}</td>
                            {canAdjust ? (
                              <td>
                                <button
                                  type="button"
                                  className="btn btn--small btn--ghost"
                                  onClick={() => openAdjust(balance.productId, product?.name ?? balance.productId.slice(0, 8))}
                                >
                                  {t('products.adjustStock')}
                                </button>
                              </td>
                            ) : null}
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              )}
            </section>
          ) : null}
        </div>

        <aside className="products-aside">
          <section className="panel">
            <div className="panel__header">
              <h2>{t('products.categories')}</h2>
            </div>
            {canManage ? (
              <form
                className="inline-add"
                onSubmit={(e) => {
                  e.preventDefault();
                  if (newCategory.trim()) createCategoryMutation.mutate(newCategory.trim());
                }}
              >
                <input
                  value={newCategory}
                  onChange={(e) => setNewCategory(e.target.value)}
                  placeholder={t('products.categoryName')}
                  maxLength={120}
                />
                <button type="submit" className="btn btn--secondary" disabled={createCategoryMutation.isPending}>
                  {t('products.addCategory')}
                </button>
              </form>
            ) : null}
            {categories.length === 0 ? (
              <p className="muted small">{t('products.noCategories')}</p>
            ) : (
              <ul className="category-list">
                {categories.map((category) => (
                  <li key={category.id}>
                    {editingCategoryId === category.id ? (
                      <form
                        className="inline-add"
                        onSubmit={(e) => {
                          e.preventDefault();
                          if (editingCategoryName.trim()) renameCategoryMutation.mutate({ id: category.id, name: editingCategoryName.trim() });
                        }}
                      >
                        <input value={editingCategoryName} onChange={(e) => setEditingCategoryName(e.target.value)} maxLength={120} autoFocus />
                        <button type="submit" className="btn btn--small btn--primary">{t('common.save')}</button>
                        <button type="button" className="btn btn--small btn--ghost" onClick={() => setEditingCategoryId(null)}>{t('common.cancel')}</button>
                      </form>
                    ) : (
                      <>
                        <span>{category.name}</span>
                        {canManage ? (
                          <span className="row-actions">
                            <button
                              type="button"
                              className="btn btn--small btn--ghost"
                              onClick={() => { setEditingCategoryId(category.id); setEditingCategoryName(category.name); }}
                            >
                              {t('common.edit')}
                            </button>
                            <button
                              type="button"
                              className="btn btn--small btn--danger-ghost"
                              onClick={() => {
                                if (window.confirm(t('products.deleteCategoryConfirm', { name: category.name }))) {
                                  deleteCategoryMutation.mutate(category.id);
                                }
                              }}
                            >
                              {t('common.delete')}
                            </button>
                          </span>
                        ) : null}
                      </>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>
        </aside>
      </div>

      <Modal open={formOpen} title={editing ? t('products.editProduct') : t('products.addProduct')} onClose={() => setFormOpen(false)} size="lg">
        <form onSubmit={submitProduct} className="form-stack">
          <div className="form-grid">
            <label className="field">
              <span>{t('common.sku')} *</span>
              <input value={form.sku} onChange={(e) => setForm({ ...form, sku: e.target.value })} maxLength={60} required />
            </label>
            <label className="field">
              <span>{t('products.name')} *</span>
              <input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} maxLength={200} required />
            </label>
            <label className="field">
              <span>{t('products.barcode')}</span>
              <input value={form.barcode} onChange={(e) => setForm({ ...form, barcode: e.target.value })} maxLength={80} />
            </label>
            <label className="field">
              <span>{t('products.category')}</span>
              <select value={form.categoryId} onChange={(e) => setForm({ ...form, categoryId: e.target.value })}>
                <option value="">{t('products.noCategory')}</option>
                {categories.map((category) => (
                  <option key={category.id} value={category.id}>{category.name}</option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>{t('products.unit')} *</span>
              <input value={form.unitName} onChange={(e) => setForm({ ...form, unitName: e.target.value })} maxLength={40} required />
            </label>
            <label className="field">
              <span>{t('products.vatRate')}</span>
              <input type="number" min={0} max={100} step="0.01" value={form.vatRate} onChange={(e) => setForm({ ...form, vatRate: e.target.value })} />
            </label>
            <label className="field">
              <span>{t('products.salePrice')} *</span>
              <input type="number" min={0} step="0.01" value={form.salePrice} onChange={(e) => setForm({ ...form, salePrice: e.target.value })} required />
            </label>
            <label className="field">
              <span>{t('products.purchasePrice')} *</span>
              <input type="number" min={0} step="0.01" value={form.purchasePrice} onChange={(e) => setForm({ ...form, purchasePrice: e.target.value })} required />
            </label>
            <label className="field field--checkbox">
              <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />
              <span>{t('products.isActive')}</span>
            </label>
            <label className="field field--checkbox">
              <input type="checkbox" checked={form.trackStock} onChange={(e) => setForm({ ...form, trackStock: e.target.checked })} />
              <span>{t('products.trackStock')}</span>
            </label>
          </div>
          {formError ? <div className="alert alert--error" role="alert">{formError}</div> : null}
          <div className="form-actions">
            <button type="button" className="btn btn--ghost" onClick={() => setFormOpen(false)} disabled={saveProductMutation.isPending}>{t('common.cancel')}</button>
            <button type="submit" className="btn btn--primary" disabled={saveProductMutation.isPending}>
              {saveProductMutation.isPending ? t('common.saving') : t('common.save')}
            </button>
          </div>
        </form>
      </Modal>

      <Modal open={adjustProduct !== null} title={adjustProduct ? t('products.adjustTitle', { name: adjustProduct.name }) : ''} onClose={closeAdjust} size="md">
        <form onSubmit={submitAdjust} className="form-stack">
          <div className="form-grid">
            <label className="field field--wide">
              <span>{t('products.warehouse')} *</span>
              <select value={adjustWarehouseId} onChange={(e) => setAdjustWarehouseId(e.target.value)} required>
                <option value="">{t('products.selectWarehouse')}</option>
                {(warehousesQuery.data ?? []).map((warehouse) => (
                  <option key={warehouse.id} value={warehouse.id}>{warehouse.name}</option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>{t('products.quantityChange')} *</span>
              <input type="number" step="0.0001" value={adjustQty} onChange={(e) => setAdjustQty(e.target.value)} required />
              <small className="field__hint">{t('products.quantityChangeHint')}</small>
            </label>
            <label className="field">
              <span>{t('products.unitCost')}</span>
              <input type="number" min={0} step="0.0001" value={adjustCost} onChange={(e) => setAdjustCost(e.target.value)} />
            </label>
            <label className="field field--wide">
              <span>{t('products.reason')} *</span>
              <input value={adjustReason} onChange={(e) => setAdjustReason(e.target.value)} placeholder={t('products.reasonPlaceholder')} maxLength={200} required />
            </label>
          </div>
          {adjustError ? <div className="alert alert--error" role="alert">{adjustError}</div> : null}
          <p className="muted small">{t('pos.priceOverrideNote')}</p>
          <div className="form-actions">
            <button type="button" className="btn btn--ghost" onClick={closeAdjust} disabled={adjustMutation.isPending}>{t('common.cancel')}</button>
            <button type="submit" className="btn btn--primary" disabled={adjustMutation.isPending}>
              {adjustMutation.isPending ? t('products.adjusting') : t('products.adjust')}
            </button>
          </div>
        </form>
      </Modal>

      <ReauthModal
        open={pendingAdjust !== null}
        actionLabel={t('products.adjustStock')}
        onCancel={() => setPendingAdjust(null)}
        onAuthorized={(token) => {
          if (pendingAdjust) adjustMutation.mutate({ body: pendingAdjust, token });
        }}
      />
    </div>
  );
}

function emptyProductForm(vatRate: string): ProductFormState {
  return {
    sku: '',
    name: '',
    barcode: '',
    categoryId: '',
    unitName: 'pcs',
    salePrice: '0',
    purchasePrice: '0',
    vatRate,
    isActive: true,
    trackStock: true
  };
}
