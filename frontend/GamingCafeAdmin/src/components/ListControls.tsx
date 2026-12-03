import React, { useMemo, useState } from 'react';
import { ChevronLeft, ChevronRight, Search } from 'lucide-react';

/** A dropdown filter: `get` reads the value to match; options come from the rows. */
export interface ListFilter<T> {
  label: string;
  get: (row: T) => string;
}

export interface ListOptions<T> {
  /** Text the search box matches against (case-insensitive). */
  text: (row: T) => (string | undefined | null)[];
  filters?: ListFilter<T>[];
  pageSize?: number;
}

export const ALL = '';

/** Pure search → filter → page step, kept separate so it can be unit tested. */
export function applyList<T>(rows: T[], options: ListOptions<T>, search: string, values: string[], page: number) {
  const size = options.pageSize ?? 20;
  const term = search.trim().toLowerCase();
  const matches = rows.filter(row =>
    (!term || options.text(row).some(value => value?.toLowerCase().includes(term))) &&
    (options.filters ?? []).every((filter, index) => !values[index] || filter.get(row) === values[index]));
  const pageCount = Math.max(1, Math.ceil(matches.length / size));
  const current = Math.min(Math.max(0, page), pageCount - 1);
  return { total: matches.length, pageCount, page: current, rows: matches.slice(current * size, (current + 1) * size) };
}

export function useList<T>(rows: T[], options: ListOptions<T>) {
  const [search, setSearchState] = useState('');
  const [values, setValues] = useState<string[]>(() => (options.filters ?? []).map(() => ALL));
  const [page, setPage] = useState(0);
  const result = applyList(rows, options, search, values, page);
  const choices = useMemo(
    () => (options.filters ?? []).map(filter => [...new Set(rows.map(filter.get).filter(Boolean))].sort()),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [rows],
  );
  return {
    ...result,
    search,
    setSearch: (value: string) => { setSearchState(value); setPage(0); },
    values,
    setValue: (index: number, value: string) => { setValues(current => current.map((v, i) => (i === index ? value : v))); setPage(0); },
    choices,
    setPage,
    filters: options.filters ?? [],
    unfilteredTotal: rows.length,
  };
}

type List = ReturnType<typeof useList<any>>;

export const ListToolbar: React.FC<{ list: List; placeholder: string }> = ({ list, placeholder }) => (
  <div className="flex flex-wrap items-center gap-3">
    <label className="relative flex-1 min-w-[220px]">
      <span className="sr-only">Search</span>
      <Search className="w-3.5 h-3.5 text-slate-500 absolute left-3 top-1/2 -translate-y-1/2" aria-hidden="true" />
      <input
        type="search"
        value={list.search}
        onChange={e => list.setSearch(e.target.value)}
        placeholder={placeholder}
        className="w-full pl-9 pr-3 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white placeholder:text-slate-500"
      />
    </label>
    {list.filters.map((filter, index) => (
      <label key={filter.label} className="flex items-center gap-2 text-xs text-slate-400">
        {filter.label}
        <select
          value={list.values[index]}
          onChange={e => list.setValue(index, e.target.value)}
          className="px-2.5 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white"
        >
          <option value={ALL}>All</option>
          {list.choices[index].map(choice => <option key={choice} value={choice}>{choice}</option>)}
        </select>
      </label>
    ))}
    <span className="text-xs text-slate-500" role="status">
      {list.total === list.unfilteredTotal ? `${list.total} records` : `${list.total} of ${list.unfilteredTotal} records`}
    </span>
  </div>
);

export const ListPager: React.FC<{ list: List }> = ({ list }) =>
  list.pageCount > 1 ? (
    <nav className="flex items-center justify-between text-xs text-slate-400" aria-label="Pagination">
      <button
        onClick={() => list.setPage(list.page - 1)}
        disabled={list.page === 0}
        className="flex items-center gap-1 px-3 py-1.5 rounded-lg bg-slate-900 border border-slate-800 disabled:opacity-40"
      >
        <ChevronLeft className="w-3.5 h-3.5" aria-hidden="true" /> Previous
      </button>
      <span>Page {list.page + 1} of {list.pageCount}</span>
      <button
        onClick={() => list.setPage(list.page + 1)}
        disabled={list.page >= list.pageCount - 1}
        className="flex items-center gap-1 px-3 py-1.5 rounded-lg bg-slate-900 border border-slate-800 disabled:opacity-40"
      >
        Next <ChevronRight className="w-3.5 h-3.5" aria-hidden="true" />
      </button>
    </nav>
  ) : null;
