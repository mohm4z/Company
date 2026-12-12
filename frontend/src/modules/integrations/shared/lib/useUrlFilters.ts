import { useSearchParams } from 'react-router';

/**
 * Filters kept in the URL (`?service=Sales&action=Updated`), so a filtered view can be linked to, shared and reloaded
 * (a request links to `/integrations/activity?correlationId=…`). Empty values are left out of the URL.
 */
export function useUrlFilters<TKey extends string>(keys: readonly TKey[]) {
  const [searchParams, setSearchParams] = useSearchParams();

  const values = Object.fromEntries(keys.map((key) => [key, searchParams.get(key) ?? ''])) as Record<TKey, string>;

  const update = (patch: Partial<Record<TKey, string>>) =>
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(patch) as [TKey, string | undefined][]) {
          if (value) next.set(key, value);
          else next.delete(key);
        }
        return next;
      },
      { replace: true },
    );

  const clear = () => setSearchParams({}, { replace: true });

  const isFiltered = keys.some((key) => values[key] !== '');

  return { values, update, clear, isFiltered };
}
