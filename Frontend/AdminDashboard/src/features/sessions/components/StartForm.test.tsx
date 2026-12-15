import { describe, it, expect, vi } from "vitest";
import { render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { StartForm } from "./StartForm";
import { seed } from "../../../test-fixtures/cafe";
import { apiClient } from "../../../../../src/services/api";
import axios from "axios";

vi.mock("../../../../../src/services/api", () => ({ apiClient: { get: vi.fn() }, API_BASE: "https://test.invalid" }));
vi.mock("../../../services/live", () => ({ useSessionAction: () => ({ act: vi.fn(), busy: false }) }));

describe("session start pricing", () => {
  it("shows the server configuration error and prevents starting without a quote", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/sessions/packages") return { data: [] } as never;
      throw new axios.AxiosError("Conflict", "ERR_BAD_RESPONSE", undefined, undefined,
        { status: 409, statusText: "Conflict", headers: {}, config: {} as never, data: { message: "The GST rate is not set. An owner must set the tax rate in Settings before sessions can be priced (billing.tax_percent)." } });
    });
    const cafe = seed();
    cafe.stations = [{ id: "pc-1", name: "PC 1", type: "PC", status: "Available" }];
    cafe.sessions = [];
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><StartForm data={cafe} close={() => {}} /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("alert")).toHaveTextContent("The GST rate is not set. An owner must set the tax rate in Settings before sessions can be priced (billing.tax_percent).");
    await waitFor(() => expect(screen.getByRole("button", { name: "Start session" })).toBeDisabled());
    expect(vi.mocked(apiClient.get).mock.calls.filter(([path]) => path === "/sessions/calculate-price")).toHaveLength(1);
  });

  it("blocks the shared quick-start and Floor form when a device has a scheduled power command", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/devices/pc-1") return { data: { id: "pc-1", registrationStatus: "APPROVED", isOnline: true, isMaintenance: false } };
      if (path === "/devices/commands/pc-1") return { data: [{ deviceId: "pc-1", commandType: "SHUTDOWN", commandStatus: "SCHEDULED" }] };
      if (path === "/sessions/calculate-price") return { data: { totalAmount: 100, quoteReference: "GCMS-Q.fixture" } };
      return { data: [] };
    });
    const cafe = seed();
    cafe.stations = [{ id: "pc-1", name: "PC 1", type: "PC", status: "Available" }];
    cafe.sessions = [];
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><StartForm data={cafe} close={() => {}} /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText(/SHUTDOWN command is SCHEDULED/)).toBeVisible();
    expect(screen.getByRole("button", { name: "Start session" })).toBeDisabled();
  });

  it("blocks StartForm when quoteReference is missing or quote rate mismatches and displays tax policy", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/devices/pc-1") return { data: { id: "pc-1", registrationStatus: "APPROVED", isOnline: true, isMaintenance: false } };
      if (path === "/devices/commands/pc-1") return { data: [] };
      if (path === "/sessions/rates") return { data: [{ id: "r1", name: "Standard", hourlyRate: 100, isActive: true, isDefault: true }] };
      if (path === "/sessions/calculate-price") {
        return {
          data: {
            pricingType: "HOURLY",
            rateId: "r-other",
            durationMinutes: 60,
            baseAmount: 100,
            discountAmount: 10,
            taxAmount: 13.73,
            gstPercentage: 18,
            taxPolicy: "Tax inclusive (18%)",
            totalAmount: 90,
            quoteReference: "GCMS-Q.mismatch",
          },
        };
      }
      return { data: [] };
    });
    const cafe = seed();
    cafe.stations = [{ id: "pc-1", name: "PC 1", type: "PC", status: "Available" }];
    cafe.sessions = [];
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><StartForm data={cafe} close={() => {}} /></MemoryRouter></QueryClientProvider>);
    await waitFor(() => {
      expect(screen.getByText(/Tax inclusive \(18%\)/)).toBeVisible();
      expect(screen.getByText(/Selected hourly rate no longer matches the quote/)).toBeVisible();
    });
    expect(screen.getByRole("button", { name: "Start session" })).toBeDisabled();
  });

  it("warns that starting a session does not lift an administrator lock", async () => {
    vi.mocked(apiClient.get).mockResolvedValue({ data: [] } as never);
    const cafe = seed();
    cafe.stations = [{ id: "pc-1", name: "PC 1", type: "PC", status: "Available", adminLocked: true }];
    cafe.sessions = [];
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><StartForm data={cafe} close={() => {}} /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText(/locked by an administrator.*send Unlock/i)).toBeVisible();
  });

  it("blocks session start when an approved station is unassigned or has an active UNKNOWN power command", async () => {
    vi.mocked(apiClient.get).mockImplementation(async (path: string) => {
      if (path === "/devices/pc-2") return { data: { id: "pc-2", registrationStatus: "APPROVED", isOnline: true, isMaintenance: false } };
      if (path === "/stations") return { data: [{ id: "pc-2", deviceId: null, isActive: true }] };
      if (path === "/sessions/calculate-price") return { data: { totalAmount: 100 } };
      return { data: [] };
    });
    const cafe = seed();
    cafe.stations = [{ id: "pc-2", name: "PC-02", type: "PC", status: "Available" }];
    cafe.sessions = [];
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><StartForm data={cafe} close={() => {}} /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText(/not assigned to an active station/i)).toBeVisible();
    expect(screen.getByRole("button", { name: "Start session" })).toBeDisabled();
  });
});
