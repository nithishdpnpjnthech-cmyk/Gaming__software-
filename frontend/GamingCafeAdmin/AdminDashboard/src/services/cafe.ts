import { loadLiveCafe } from "./live";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAuth, useToasts } from "../../../shared-ui/src/store";
import type { Cafe } from "../types";
import { useBranch, type Branch } from "./branches";

export const cafeQueryKey = (branch: Branch) => ["cafe", branch];

export const notConnectedMessage =
  "This action is not connected to the server yet. Nothing was saved.";

// Everything shown in the shell comes from the API. Modules that have no
// backend yet start empty instead of showing sample data.
export function emptyCafe(): Cafe {
  return {
    stations: [],
    sessions: [],
    members: [],
    menu: [],
    bookings: [],
    staff: [],
    tournaments: [],
    orders: [],
    games: [],
    notices: [],
    plans: [],
    settings: {
      business: "",
      hours: "",
      tax: 0,
      coupon: "",
      discount: 0,
      stationGroups: "",
      alerts: false,
    },
    activity: [],
    invoices: [],
  };
}

// Old builds kept sample cafe data in the browser. Remove it so it can't be read again.
for (const key of Object.keys(localStorage)) {
  if (key.startsWith("gcms-cafe-v1")) localStorage.removeItem(key);
}

export async function getCafe(_branch: Branch) {
  return loadLiveCafe(emptyCafe());
}

export async function updateCafe(
  _change: (draft: Cafe) => void,
  _description: string,
  _staff?: string,
  _branch?: Branch,
): Promise<Cafe> {
  throw new Error(notConnectedMessage);
}

export function useCafe() {
  const branch = useBranch((state) => state.branch);
  return useQuery({
    queryKey: cafeQueryKey(branch),
    queryFn: () => getCafe(branch),
    refetchInterval: 15000,
  });
}

export function useCafeUpdate() {
  const cache = useQueryClient();
  const currentBranch = useBranch((state) => state.branch);
  const notify = useToasts((s) => s.notify);
  const mutation = useMutation({
    mutationFn: ({
      change,
      message,
      branch,
      staff,
    }: {
      change: (draft: Cafe) => void;
      message: string;
      branch: Branch;
      staff: string;
    }) => updateCafe(change, message, staff, branch),
    onSuccess: (data, { message, branch }) => {
      cache.setQueryData(cafeQueryKey(branch), data);
      notify(message);
    },
    onError: (error) => notify(error.message),
  });
  const context = () => ({
    branch: currentBranch,
    staff: useAuth.getState().user?.name ?? "System",
  });
  return {
    busy: mutation.isPending,
    saveAsync: (change: (draft: Cafe) => void, message: string) =>
      mutation.mutateAsync({ change, message, ...context() }),
    save: (change: (draft: Cafe) => void, message: string, done?: () => void) =>
      mutation.mutate({ change, message, ...context() }, { onSuccess: done }),
  };
}
