import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { CustomerDto, CustomerRequest } from '@shared/api/generated/sales/model';
import { type ErrorCodeMap, ErrorCodes, fieldErrorsFor, isApiError, isConcurrencyConflict } from '@shared/api/problemDetails';
import { Can } from '@shared/auth/permissions';
import { useDebounce } from '@shared/hooks/useDebounce';
import { Button, ConfirmDialog, EmptyState, ErrorAlert, Input, LoadError, Pagination, type SelectOption } from '@shared/ui';
import { salesPermissions } from '../../permissions';
import { useCreateCustomerMutation, useDeleteCustomerMutation, useUpdateCustomerMutation } from './api/useCustomerMutations';
import { useCustomersQuery } from './api/useCustomersQuery';
import { useSalesWarehousesQuery } from './api/useSalesWarehousesQuery';
import { CustomerFormDialog } from './components/CustomerFormDialog';
import { CustomersTable } from './components/CustomersTable';
import type { CustomerFormValues } from './schema';
import styles from './CustomersPage.module.scss';

const PAGE_SIZE = 10;

type FormState = { mode: 'closed' } | { mode: 'create' } | { mode: 'edit'; customer: CustomerDto };

/** Error codes whose message the form shows in the user's language on the field they belong to. */
const knownFieldErrors: ErrorCodeMap = {
  [ErrorCodes.Sales.Customer.TaxNumber.Invalid]: ['taxNumber', 'customers.validation.taxNumberInvalid'],
  // 422: the tax registry answered that it does not know the number. Nothing was saved.
  [ErrorCodes.Sales.Customer.TaxNumber.Rejected]: ['taxNumber', 'customers.validation.taxNumberRejected'],
};

/** 503 codes of a save that could not verify the tax number → the title of the error shown above the form. */
const verificationFailures: Readonly<Record<string, string>> = {
  [ErrorCodes.Sales.Customer.TaxNumber.VerificationUnavailable]: 'customers.taxNumberUnavailable',
  [ErrorCodes.Sales.Customer.TaxNumber.VerificationTimedOut]: 'customers.taxNumberTimedOut',
};

/**
 * Turns a failed save into per-field messages: 409 → "email taken", 400/422 → the server's field messages (known codes
 * translated). A stale version (someone else saved first) is no field's fault: none, so the form shows the reload message
 * instead.
 */
function toFieldErrors(error: unknown): Partial<Record<keyof CustomerFormValues, string>> | undefined {
  if (!isApiError(error) || isConcurrencyConflict(error)) return undefined;
  if (error.status === 409) return { email: 'customers.validation.emailTaken' };
  const fieldErrors: Partial<Record<keyof CustomerFormValues, string>> = fieldErrorsFor(error, knownFieldErrors) ?? {};
  // The warehouse was deleted in Inventory between loading the list and saving.
  if (fieldErrors.defaultWarehouseId) fieldErrors.defaultWarehouseId = 'customers.validation.warehouseUnknown';
  return fieldErrors;
}

/** The title of a failed save shown above the form: a tax-registry failure (503) says so, anything else is generic. */
function saveFailedTitle(error: unknown): string {
  const code = isApiError(error) ? error.codes.find((c) => c in verificationFailures) : undefined;
  return code ? verificationFailures[code]! : 'customers.saveFailed';
}

/** Form values → API body: '' in the drop-down means "no default warehouse", '' tax number means "none". */
function toRequest(values: CustomerFormValues): CustomerRequest {
  return { ...values, defaultWarehouseId: values.defaultWarehouseId || null, taxNumber: values.taxNumber || null };
}

/** Customers CRUD: list + search + paging, create/edit in a dialog, delete with confirmation. */
export function CustomersPage() {
  const { t } = useTranslation('sales');
  const [search, setSearch] = useState('');
  // Cursor paging (round-3 item 4): cursors[i] loads page i + 2; going back drops the last one.
  const [cursors, setCursors] = useState<string[]>([]);
  const [form, setForm] = useState<FormState>({ mode: 'closed' });
  const [toDelete, setToDelete] = useState<CustomerDto | null>(null);
  const debouncedSearch = useDebounce(search.trim(), 300);

  // The first page of a search also asks for the total; later pages read it from that page's cached result, so the
  // count runs once per search, not on every page.
  const firstPageParams = { search: debouncedSearch || undefined, pageSize: PAGE_SIZE, includeTotal: true };
  const firstPageQuery = useCustomersQuery(firstPageParams);
  const pageCursor = cursors.at(-1);
  const customersQuery = useCustomersQuery(pageCursor ? { search: firstPageParams.search, pageSize: PAGE_SIZE, cursor: pageCursor } : firstPageParams);
  const page = cursors.length + 1;
  const totalCount = firstPageQuery.data?.totalCount ?? undefined;
  const createMutation = useCreateCustomerMutation();
  const updateMutation = useUpdateCustomerMutation();
  const deleteMutation = useDeleteCustomerMutation();
  // Loaded when the form opens and refetched live (realtime `sales.warehouses`): a warehouse added in Inventory shows up.
  const warehousesQuery = useSalesWarehousesQuery(form.mode !== 'closed');
  const saveMutation = form.mode === 'edit' ? updateMutation : createMutation;

  const openForm = (next: FormState) => {
    createMutation.reset();
    updateMutation.reset();
    setForm(next);
  };

  const handleSubmit = (values: CustomerFormValues) => {
    const onSuccess = () => setForm({ mode: 'closed' });
    if (form.mode === 'edit') updateMutation.mutate({ id: form.customer.id, request: { ...toRequest(values), version: form.customer.version } }, { onSuccess });
    else createMutation.mutate(toRequest(values), { onSuccess });
  };

  const handleDelete = () => {
    if (!toDelete) return;
    deleteMutation.mutate(toDelete.id, {
      onSuccess: () => {
        setToDelete(null);
        // Deleting the last row of a page moves back one page.
        if (customersQuery.data?.items.length === 1 && cursors.length > 0) setCursors(cursors.slice(0, -1));
      },
    });
  };

  // Stable references: the dialog resets / sets errors when these change, not on every render.
  const editedCustomer = form.mode === 'edit' ? form.customer : undefined;
  const initialValues = useMemo<CustomerFormValues | undefined>(
    () =>
      editedCustomer
        ? {
            name: editedCustomer.name,
            email: editedCustomer.email,
            phone: editedCustomer.phone,
            defaultWarehouseId: editedCustomer.defaultWarehouseId ?? '',
            taxNumber: editedCustomer.taxNumber ?? '',
          }
        : undefined,
    [editedCustomer],
  );
  const warehouses = warehousesQuery.data;
  const warehousesFailed = warehousesQuery.isError;
  const warehouseOptions = useMemo<SelectOption[] | undefined>(() => {
    if (!warehouses && !warehousesFailed) return undefined;
    const options = (warehouses ?? []).map((w) => ({ value: w.id, label: `${w.code} - ${w.name} (${w.location})` }));
    // Keep the customer's current warehouse selectable even if Inventory deleted it since.
    const current = editedCustomer?.defaultWarehouseId;
    if (current && !options.some((o) => o.value === current)) {
      options.unshift({ value: current, label: `${editedCustomer.defaultWarehouseName ?? current} (${t('customers.warehouseRemoved')})` });
    }
    return options;
  }, [warehouses, warehousesFailed, editedCustomer, t]);
  const fieldErrors = useMemo(() => toFieldErrors(saveMutation.error), [saveMutation.error]);
  const hasFieldErrors = fieldErrors && Object.keys(fieldErrors).length > 0;
  const data = customersQuery.data;

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>{t('customers.title')}</h1>
          <p className={styles.subtitle}>{t('customers.subtitle')}</p>
        </div>
        <Can permission={salesPermissions.customers.manage}>
          <Button variant="primary" onClick={() => openForm({ mode: 'create' })}>
            {t('customers.new')}
          </Button>
        </Can>
      </header>

      <Input
        type="search"
        className={styles.search}
        value={search}
        placeholder={t('customers.searchPlaceholder')}
        aria-label={t('customers.searchLabel')}
        onChange={(event) => {
          setSearch(event.target.value);
          setCursors([]);
        }}
      />

      {customersQuery.isError ? (
        <LoadError error={customersQuery.error} title={t('customers.loadFailed')} onRetry={() => void customersQuery.refetch()} />
      ) : (
        <>
          <CustomersTable
            customers={data?.items}
            isLoading={customersQuery.isPending}
            onEdit={(customer) => openForm({ mode: 'edit', customer })}
            onDelete={(customer) => {
              deleteMutation.reset();
              setToDelete(customer);
            }}
            empty={
              debouncedSearch ? (
                <EmptyState title={t('customers.noMatches')} />
              ) : (
                <EmptyState title={t('customers.emptyTitle')}>{t('customers.emptyBody')}</EmptyState>
              )
            }
          />
          {data && totalCount !== undefined && totalCount > 0 && (
            <Pagination
              page={page}
              pageSize={PAGE_SIZE}
              totalCount={totalCount}
              hasNext={data.nextCursor !== null}
              onPageChange={(next) => {
                if (next > page && data.nextCursor) setCursors([...cursors, data.nextCursor]);
                else if (next < page) setCursors(cursors.slice(0, -1));
              }}
            />
          )}
        </>
      )}

      <CustomerFormDialog
        open={form.mode !== 'closed'}
        title={form.mode === 'edit' ? t('customers.editTitle') : t('customers.createTitle')}
        initialValues={initialValues}
        warehouseOptions={warehouseOptions}
        warehouseHint={warehousesFailed ? t('customers.warehousesLoadFailed') : t('customers.warehouseHint')}
        isPending={saveMutation.isPending}
        fieldErrors={fieldErrors}
        formError={saveMutation.isError && !hasFieldErrors ? <ErrorAlert error={saveMutation.error} title={t(saveFailedTitle(saveMutation.error))} /> : undefined}
        onSubmit={handleSubmit}
        onClose={() => setForm({ mode: 'closed' })}
      />

      <ConfirmDialog
        open={toDelete !== null}
        title={t('customers.deleteTitle')}
        tone="danger"
        confirmLabel={t('customers.delete')}
        isPending={deleteMutation.isPending}
        error={deleteMutation.isError ? <ErrorAlert error={deleteMutation.error} title={t('customers.deleteFailed')} /> : undefined}
        onConfirm={handleDelete}
        onCancel={() => setToDelete(null)}
      >
        <p>{t('customers.deleteBody', { name: toDelete?.name ?? '' })}</p>
      </ConfirmDialog>
    </div>
  );
}
