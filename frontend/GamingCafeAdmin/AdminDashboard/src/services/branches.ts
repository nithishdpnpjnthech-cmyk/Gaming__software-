import { create } from "zustand";
import { persist } from "zustand/middleware";
import { apiClient } from "../../../src/services/api";
import type { BranchSummary } from "../../../src/types";

export const DEFAULT_BRANCH_ID = "8d96b9bb-59c0-4ec9-8516-8fd899b79f31";

export const branches = {
  [DEFAULT_BRANCH_ID]: "Default",
  central: "Central",
  riverside: "Riverside",
} as Record<string, string>;

export type Branch = string;

interface BranchStoreState {
  branch: Branch;
  items: BranchSummary[];
  loading: boolean;
  selectBranch: (branch: Branch) => void;
  setUserBranch: (branchId?: string | null) => void;
  loadBranches: () => Promise<BranchSummary[]>;
}

export const useBranch = create<BranchStoreState>()(
  persist(
    (set, get) => ({
      branch: localStorage.getItem("gcms_branch_id") || DEFAULT_BRANCH_ID,
      items: [],
      loading: false,
      selectBranch: (branch) => {
        if (branch) localStorage.setItem("gcms_branch_id", branch);
        else localStorage.removeItem("gcms_branch_id");
        set({ branch: branch || DEFAULT_BRANCH_ID });
      },
      setUserBranch: (branchId) => {
        if (!branchId) return;
        const current = get().branch;
        if (!current || current === "central" || !current.includes("-")) {
          localStorage.setItem("gcms_branch_id", branchId);
          set({ branch: branchId });
        }
      },
      loadBranches: async () => {
        set({ loading: true });
        try {
          const { data } = await apiClient.get<BranchSummary[]>("/branches");
          const current = get().branch;
          const validCurrent = data.find((b) => b.id === current);
          const nextBranch = validCurrent?.id ?? data[0]?.id ?? DEFAULT_BRANCH_ID;
          localStorage.setItem("gcms_branch_id", nextBranch);
          set({ items: data, branch: nextBranch, loading: false });
          return data;
        } catch {
          set({ loading: false });
          return get().items;
        }
      },
    }),
    { name: "gcms-branch", partialize: (state) => ({ branch: state.branch }) },
  ),
);
