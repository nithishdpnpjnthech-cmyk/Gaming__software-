import { isAxiosError } from "axios";

type ApiErrorBody = {
  message?: string;
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
  correlationId?: string;
};

export function readApiError(error: unknown) {
  if (!isAxiosError<ApiErrorBody>(error)) {
    return { message: error instanceof Error ? error.message : "The request failed.", network: false };
  }
  const response = error.response;
  if (!response) {
    return { message: "Can't reach the server", correlationId: undefined, network: true, status: undefined };
  }
  const validation = Object.values(response.data?.errors ?? {}).flat().filter(Boolean).join(" ");
  const serverMessage = response.data?.message || validation || response.data?.detail || response.data?.title;
  const fallbackByStatus =
    response.status === 401 ? "Your session has expired or you are unauthorized. Sign in again."
      : response.status === 403 ? "You don't have permission for this action"
      : response.status === 404 ? "The requested device, session, or command was not found."
      : response.status === 409 ? "The request conflicted with the current server state. Refresh and try again."
      : response.status === 400 || response.status === 422 ? "Validation failed. Check the request values and try again."
      : response.status >= 500 ? "The server is currently unavailable. Try again shortly."
      : "The server returned an error.";
  return {
    message: response.status === 403 ? "You don't have permission for this action" : (serverMessage || fallbackByStatus),
    correlationId: response.data?.correlationId,
    network: false,
    status: response.status,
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
