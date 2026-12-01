import { create } from "zustand";
import { persist } from "zustand/middleware";

export const branches = { central: "Central", riverside: "Riverside" } as const;
export type Branch = keyof typeof branches;

export const useBranch = create<{
  branch: Branch;
  selectBranch: (branch: Branch) => void;
}>()(
  persist(
    (set) => ({ branch: "central", selectBranch: (branch) => set({ branch }) }),
    { name: "gcms-branch" },
  ),
);
