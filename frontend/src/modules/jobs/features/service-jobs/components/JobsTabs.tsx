import { useRef, type KeyboardEvent } from 'react';
import { cx } from '@shared/lib/cx';
import styles from './JobsTabs.module.scss';

export interface JobsTab<TId extends string> {
  id: TId;
  label: string;
}

export interface JobsTabsProps<TId extends string> {
  tabs: readonly JobsTab<TId>[];
  selected: TId;
  /** Id prefix of the tab and panel elements (`<prefix>-tab-<id>`, `<prefix>-panel-<id>`). */
  idPrefix: string;
  label: string;
  onSelect: (id: TId) => void;
}

/**
 * ARIA tab list: arrow keys move between tabs (the reading direction is respected in Arabic), Home/End jump.
 * The page renders the panel with `id=<prefix>-panel-<selected>`. Presentational.
 */
export function JobsTabs<TId extends string>({ tabs, selected, idPrefix, label, onSelect }: JobsTabsProps<TId>) {
  const refs = useRef<(HTMLButtonElement | null)[]>([]);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const index = tabs.findIndex((tab) => tab.id === selected);
    const rtl = getComputedStyle(event.currentTarget).direction === 'rtl';
    const forward = rtl ? 'ArrowLeft' : 'ArrowRight';
    const backward = rtl ? 'ArrowRight' : 'ArrowLeft';
    let next: number;
    if (event.key === forward) next = (index + 1) % tabs.length;
    else if (event.key === backward) next = (index - 1 + tabs.length) % tabs.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = tabs.length - 1;
    else return;
    event.preventDefault();
    const tab = tabs[next];
    if (!tab) return;
    onSelect(tab.id);
    refs.current[next]?.focus();
  };

  return (
    <div role="tablist" aria-label={label} className={styles.tabs} onKeyDown={onKeyDown}>
      {tabs.map((tab, index) => {
        const active = tab.id === selected;
        return (
          <button
            key={tab.id}
            ref={(element) => {
              refs.current[index] = element;
            }}
            type="button"
            role="tab"
            id={`${idPrefix}-tab-${tab.id}`}
            aria-selected={active}
            aria-controls={`${idPrefix}-panel-${tab.id}`}
            tabIndex={active ? 0 : -1}
            className={cx(styles.tab, active && styles.active)}
            onClick={() => onSelect(tab.id)}
          >
            {tab.label}
          </button>
        );
      })}
    </div>
  );
}
