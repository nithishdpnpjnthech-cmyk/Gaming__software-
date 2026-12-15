import { afterEach, describe, expect, it } from "vitest";
import type { InternalAxiosRequestConfig } from "axios";
import { apiClient } from "./api";
import { devices } from "./devices";

// The audit feed is the whole business's: the server refuses it while one branch is selected.
describe("activity history request", () => {
  const original = apiClient.defaults.adapter;
  afterEach(() => { apiClient.defaults.adapter = original; localStorage.clear(); });

  const capture = () => {
    const sent: InternalAxiosRequestConfig[] = [];
    apiClient.defaults.adapter = async config => { sent.push(config); return { data: [], status: 200, statusText: "OK", headers: {}, config }; };
    return sent;
  };

  it("does not narrow the audit feed to the selected branch", async () => {
    localStorage.setItem("gcms_branch_id", "11111111-1111-1111-1111-111111111111");
    const sent = capture();

    await devices.auditLog(100);

    expect(sent[0].headers["X-Branch-Id"]).toBeUndefined();
  });

  it("keeps the selected branch on other requests", async () => {
    localStorage.setItem("gcms_branch_id", "11111111-1111-1111-1111-111111111111");
    const sent = capture();

    await apiClient.get("/devices");

    expect(sent[0].headers["X-Branch-Id"]).toBe("11111111-1111-1111-1111-111111111111");
  });
});
