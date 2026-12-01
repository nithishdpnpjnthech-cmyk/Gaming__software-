import { StrictMode, type ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Providers } from "./ui";
import "./main.css";
import "./warm.css";
import "./polish.css";
export function mount(app: ReactNode) {
  const target = document.getElementById("root");
  if (!target) throw new Error("Missing application root");
  const client = new QueryClient({
    defaultOptions: { queries: { staleTime: 15000, retry: 1 } },
  });
  createRoot(target).render(
    <StrictMode>
      <QueryClientProvider client={client}>
        <BrowserRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Providers>{app}</Providers>
        </BrowserRouter>
      </QueryClientProvider>
    </StrictMode>,
  );
}
