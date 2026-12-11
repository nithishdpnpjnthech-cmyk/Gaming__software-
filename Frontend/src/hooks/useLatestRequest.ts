import { useCallback, useEffect, useRef } from 'react';

/**
 * "Latest request wins" for a data loader.
 *
 * A loader that runs again whenever its inputs change (a search box, a page number, a date range) can have several
 * requests in flight at once, and the network does not promise they finish in the order they started. With no guard,
 * the slow answer to an old question lands after the answer to the current one and silently replaces it: the screen then
 * shows rows for filters that are no longer selected, and nothing says so. On an audit log or a billing report that is
 * worse than an error message.
 *
 * Call the returned `begin()` at the start of every load. It returns an `isCurrent()` check that stays true only until
 * the next `begin()` on the same hook, or until the component unmounts. Apply a result (data, error or the loading flag)
 * only while `isCurrent()` is true, and the response to the newest request is the one on screen.
 *
 * Use one hook per independent loader: an inbox and an outbox must not cancel each other.
 *
 * `begin` never changes identity, so it can be listed in a `useCallback` or `useEffect` dependency array without
 * making that callback or effect run again.
 */
export function useLatestRequest(): () => () => boolean {
  const latest = useRef(0);

  // Leaving the page supersedes whatever is still in flight, so a late response cannot touch an unmounted component.
  useEffect(() => () => {
    latest.current += 1;
  }, []);

  return useCallback(() => {
    latest.current += 1;
    const ticket = latest.current;
    return () => ticket === latest.current;
  }, []);
}
