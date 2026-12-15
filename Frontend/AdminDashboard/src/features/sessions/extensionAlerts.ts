import { useEffect, useRef } from "react";
import { useQuery } from "@tanstack/react-query";
import { apiClient } from "../../../../src/services/api";
import type { SessionExtensionRequest } from "../../../../src/types";
import { useToasts } from "../../../../shared-ui/src/store";
import { pendingExtensionsKey } from "../../services/live";

/**
 * Pending "add time" requests from players, watched on every page. The list is the server's, so a request made while
 * the dashboard was closed, disconnected or in a background tab is still shown.
 */
export function useExtensionRequestAlerts({ enabled, stationName }: { enabled: boolean; stationName: (deviceId: string) => string | undefined }) {
  const query = useQuery({
    queryKey: pendingExtensionsKey,
    enabled,
    queryFn: async () => (await apiClient.get<SessionExtensionRequest[]>("/sessions/extension-requests/pending")).data,
    refetchInterval: 5000,
    refetchIntervalInBackground: true,
    retry: false,
  });
  const notify = useToasts(state => state.notify);
  const seen = useRef<Set<string>>();
  const name = useRef(stationName);
  name.current = stationName;
  const data = query.data;
  useEffect(() => {
    if (!Array.isArray(data)) return;
    for (const request of data) {
      if (seen.current && !seen.current.has(request.id)) {
        notify(`${name.current(request.deviceId) ?? request.deviceCode ?? "A station"} asks for ${request.requestedDurationMinutes} more minutes. Review it in Session manager.`);
      }
    }
    seen.current = new Set(data.map(request => request.id));
  }, [data, notify]);
  return Array.isArray(data) ? data.length : 0;
}
