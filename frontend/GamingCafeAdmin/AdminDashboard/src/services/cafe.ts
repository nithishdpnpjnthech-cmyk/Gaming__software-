import { loadLiveCafe } from "./live";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAuth, useToasts } from "../../../shared-ui/src/store";
import { seed } from "../mock-data/cafe";
import type { Cafe } from "../types";
import { branches, useBranch, type Branch } from "./branches";
const storageKey = (branch: Branch) =>
  branch === "central" ? "gcms-cafe-v1" : "gcms-cafe-v1-" + branch;
export const cafeQueryKey = (branch: Branch) => ["cafe", branch];
const delay = () =>
  new Promise<void>((resolve) => window.setTimeout(resolve, 180));
function read(branch: Branch): Cafe {
  const key = storageKey(branch);
  const raw = localStorage.getItem(key);
  if (raw) {
    try {
      return JSON.parse(raw) as Cafe;
    } catch {
      /* Recover invalid demo storage. */
    }
  }
  const data = seed();
  if (branch !== "central") data.settings.business += " - " + branches[branch];
  localStorage.setItem(key, JSON.stringify(data));
  return data;
}
export async function getCafe(branch: Branch) {
  await delay();
  return localStorage.getItem("gcms_token") ? loadLiveCafe(read(branch)) : read(branch);
}
export async function updateCafe(
  change: (draft: Cafe) => void,
  description: string,
  staff = useAuth.getState().user?.name ?? "System",
  branch = useBranch.getState().branch,
) {
  await delay();
  const draft = read(branch);
  change(draft);
  const time = Date.now();
  draft.audit = [
    { action: description, staff, time },
    ...(draft.audit ?? []),
  ].slice(0, 100);
  draft.activityTimes = [
    time,
    ...draft.activity.map((_, index) => draft.activityTimes?.[index] ?? null),
  ].slice(0, 100);
  draft.activity = [description, ...draft.activity].slice(0, 100);
  localStorage.setItem(storageKey(branch), JSON.stringify(draft));
  return localStorage.getItem("gcms_token") ? loadLiveCafe(draft) : draft;
}
export function useCafe() {
  const branch = useBranch((state) => state.branch);
  return useQuery({
    queryKey: cafeQueryKey(branch),
    queryFn: () => getCafe(branch),
    refetchInterval: localStorage.getItem("gcms_token") ? 15000 : false,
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
