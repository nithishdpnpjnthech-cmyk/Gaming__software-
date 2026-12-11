/**
 * The two ends of a "from this date to that date" filter, as UTC instants.
 *
 * The end of the range is the last millisecond of the chosen day, not 23:59:59.000: every filter on the server is
 * "at or before", so a payment, expense or audit entry made in the final second of the last day would otherwise be
 * left out of the report and its export.
 */
export const startOfDayUtc = (date: string): string => `${date}T00:00:00Z`;
export const endOfDayUtc = (date: string): string => `${date}T23:59:59.999Z`;
