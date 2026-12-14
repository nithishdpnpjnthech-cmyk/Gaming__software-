import { renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { useLatestRequest } from './useLatestRequest';

describe('useLatestRequest', () => {
  it('a new request supersedes the one before it, and only the newest is current', () => {
    const { result } = renderHook(() => useLatestRequest());

    const first = result.current();
    expect(first()).toBe(true);

    const second = result.current();
    expect(first()).toBe(false);
    expect(second()).toBe(true);

    const third = result.current();
    expect(first()).toBe(false);
    expect(second()).toBe(false);
    expect(third()).toBe(true);
  });

  it('leaving the page supersedes whatever is still in flight', () => {
    const { result, unmount } = renderHook(() => useLatestRequest());
    const inFlight = result.current();
    expect(inFlight()).toBe(true);

    unmount();

    expect(inFlight()).toBe(false);
  });

  it('begin keeps its identity across renders, so listing it as a dependency never re-runs a loader', () => {
    const { result, rerender } = renderHook(() => useLatestRequest());
    const begin = result.current;

    rerender();
    rerender();

    expect(result.current).toBe(begin);
  });

  it('separate hooks are independent: an inbox request does not cancel an outbox request', () => {
    const { result } = renderHook(() => ({ inbox: useLatestRequest(), outbox: useLatestRequest() }));

    const inbox = result.current.inbox();
    const outbox = result.current.outbox();
    const newerInbox = result.current.inbox();

    expect(inbox()).toBe(false);
    expect(newerInbox()).toBe(true);
    expect(outbox()).toBe(true);
  });
});
