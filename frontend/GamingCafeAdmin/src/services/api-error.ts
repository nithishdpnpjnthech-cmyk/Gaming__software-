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
