import { isAxiosError } from "axios";

type ApiErrorBody = {
  message?: string;
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
  correlationId?: string;
};

export function readApiError(error: unknown) {
  const axiosError = isAxiosError<ApiErrorBody>(error);
  const response = axiosError
    ? error.response
    : (typeof error === "object" && error !== null && "response" in error
      ? (error as { response?: { status?: number; data?: ApiErrorBody } }).response
      : undefined);
  if (!axiosError && !response) {
    return { message: error instanceof Error ? error.message : "The request failed.", network: false };
  }
  // A proxy or gateway in front of the API answers 502/503/504 when the API itself is down.
  const status = response?.status;
  const unreachable = !response || (status !== undefined && [502, 503, 504].includes(status) && !response.data?.message);
  return {
    message: unreachable ? "Can't reach the server" : status === 403
      ? "You don't have permission for this action"
      : response.data?.message || response.data?.title || response.data?.detail || "The server returned an error.",
    correlationId: response?.data?.correlationId,
    network: unreachable,
  };
}

/** The server's own message for a failed request, or the error's message, or the fallback. */
export function apiMessage(error: unknown, fallback?: string) {
  const server = isAxiosError<ApiErrorBody>(error) ? error.response?.data?.message : undefined;
  return server || fallback || (error instanceof Error ? error.message : "The request failed.");
}

const sessionActions: [RegExp, string][] = [
  [/\/pause$/, "pause the session"],
  [/\/resume$/, "resume the session"],
  [/\/end$/, "end the session"],
  [/\/extend$/, "extend the session"],
  [/\/start$/, "start the session"],
  [/\/review$/, "review the extension request"],
];

/** "Could not pause the session. Can't reach the server." Says which session action failed and why. */
export function sessionActionError(path: string, reason: string) {
  const action = sessionActions.find(([pattern]) => pattern.test(path))?.[1] ?? "update the session";
  return `Could not ${action}. ${reason.trim().replace(/\.+$/, "")}.`;
}

export function readLoginError(error: unknown): string {
  const info = readApiError(error);
  const status = isAxiosError(error) ? error.response?.status : undefined;
  if (info.network || (status !== undefined && status >= 500)) {
    return "The sign-in server is unavailable. Try again when the server is reachable.";
  }

  switch (status) {
    case 401: return "Invalid username or password, or the account is inactive. Check your credentials and try again.";
    case 403: return "You don't have permission to sign in to this dashboard.";
    case 429: return "Too many sign-in attempts. Wait a moment and try again.";
    default: return "Sign-in could not be completed. Try again.";
  }
}

/** Shape of an axios-style error as read by legacy page handlers. */
export type ApiErrorLike = { response?: { data?: { message?: string } }; message?: string };
