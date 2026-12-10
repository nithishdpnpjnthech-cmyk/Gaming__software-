import { create } from "zustand";
import { persist } from "zustand/middleware";
import type { Role } from "./types";

interface Auth {
  user: { name: string; role: Role } | null;
  signIn: (name: string, role: Role) => void;
  signOut: () => void;
}
export const useAuth = create<Auth>()(
  persist(
    (set) => ({
      user: null,
      signIn: (name, role) => set({ user: { name, role } }),
      signOut: () => set({ user: null }),
    }),
    { name: "gcms-dashboard-auth" },
  ),
);
interface Toasts {
  messages: { id: string; text: string }[];
  notify: (text: string) => void;
  dismiss: (id: string) => void;
}
export const useToasts = create<Toasts>((set, get) => ({
  messages: [],
  dismiss: (id) =>
    set(({ messages }) => ({
      messages: messages.filter((message) => message.id !== id),
    })),
  notify: (text) => {
    const id = crypto.randomUUID();
    set(({ messages }) => ({ messages: [...messages, { id, text }] }));
    window.setTimeout(() => get().dismiss(id), 4500);
  },
}));
