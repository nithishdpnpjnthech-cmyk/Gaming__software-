import { describe, it, expect } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { applyList, ListPager, ListToolbar, useList, type ListOptions } from './ListControls';

type Row = { id: number; user: string; action: string };
const rows: Row[] = Array.from({ length: 45 }, (_, i) => ({
  id: i,
  user: i % 3 === 0 ? 'admin' : 'j01-manager',
  action: i % 2 === 0 ? 'DEVICE_APPROVED' : 'COMMAND_DISPATCHED',
}));
const options: ListOptions<Row> = {
  text: row => [row.user, row.action],
  filters: [{ label: 'Action', get: row => row.action }],
  pageSize: 20,
};

describe('applyList', () => {
  it('pages the rows', () => {
    const first = applyList(rows, options, '', [''], 0);
    expect(first).toMatchObject({ total: 45, pageCount: 3, page: 0 });
    expect(first.rows).toHaveLength(20);
    expect(applyList(rows, options, '', [''], 2).rows).toHaveLength(5);
  });

  it('clamps a page past the end to the last page', () => {
    expect(applyList(rows, options, '', [''], 9).page).toBe(2);
  });

  it('searches case-insensitively and combines with filters', () => {
    expect(applyList(rows, options, 'ADMIN', [''], 0).total).toBe(15);
    expect(applyList(rows, options, 'admin', ['DEVICE_APPROVED'], 0).total).toBe(8);
    expect(applyList(rows, options, 'nobody', [''], 0)).toMatchObject({ total: 0, pageCount: 1, rows: [] });
  });
});

function Harness() {
  const list = useList(rows, options);
  return (
    <>
      <ListToolbar list={list} placeholder="Search" />
      <ul>{list.rows.map(row => <li key={row.id}>{row.id}</li>)}</ul>
      <ListPager list={list} />
    </>
  );
}

describe('list controls', () => {
  it('moves between pages and resets to page 1 when the search changes', () => {
    render(<Harness />);
    expect(screen.getByText('Page 1 of 3')).toBeTruthy();
    fireEvent.click(screen.getByText('Next'));
    expect(screen.getByText('Page 2 of 3')).toBeTruthy();
    fireEvent.change(screen.getByPlaceholderText('Search'), { target: { value: 'admin' } });
    expect(screen.getByText('15 of 45 records')).toBeTruthy();
    expect(screen.queryByText(/Page \d of/)).toBeNull();
  });

  it('offers filter options taken from the data', () => {
    render(<Harness />);
    const select = screen.getByRole('combobox') as HTMLSelectElement;
    expect([...select.options].map(o => o.text)).toEqual(['All', 'COMMAND_DISPATCHED', 'DEVICE_APPROVED']);
    fireEvent.change(select, { target: { value: 'DEVICE_APPROVED' } });
    expect(screen.getByText('23 of 45 records')).toBeTruthy();
  });
});
