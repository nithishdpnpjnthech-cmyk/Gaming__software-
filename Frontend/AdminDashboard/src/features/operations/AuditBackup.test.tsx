import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";
import { seed } from "../../test-fixtures/cafe";
import { AuditBackup } from "./AuditBackup";

describe("Audit and backup", () => {
  it("does not present a browser snapshot as a server backup", () => {
    render(<MemoryRouter><AuditBackup data={seed()} /></MemoryRouter>);
    expect(screen.getByRole("button", { name: /backup now/i })).toBeDisabled();
    expect(screen.getByText(/Browser snapshots are not database backups/)).toBeTruthy();
    expect(screen.getByRole("link", { name: /open audit logs/i }).getAttribute("href")).toBe("/audit-logs");
  });
});
