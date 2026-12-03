import { isAxiosError } from "axios";

export function readApiError(error: unknown) {
  if (!isAxiosError<{ message?: string; correlationId?: string }>(error)) {
    return { message: error instanceof Error ? error.message : "The request failed.", network: false };
  }
  const response = error.response;
  return {
    message: !response ? "Can't reach the server" : response.status === 403
      ? "You don't have permission for this action"
      : response.data?.message || "The server returned an error.",
    correlationId: response?.data?.correlationId,
    network: !response,
  };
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
