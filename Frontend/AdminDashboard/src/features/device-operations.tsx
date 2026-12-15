import { useEffect, useRef, useState, type ReactNode } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useSearchParams } from "react-router-dom";
import { Activity, Lock, Unlock, Power, RotateCw, Moon, Timer, Radio, MessageSquare, Wrench, RefreshCw, Gamepad2, XCircle, Download } from "lucide-react";
import { isAxiosError } from "axios";
import { DataTable, Drawer, EmptyState, FormField, Modal, PageHeading, QueryState, StatusBadge } from "../../../shared-ui/src/ui";
import { useAuth, useToasts } from "../../../shared-ui/src/store";
import { apiClient } from "../../../src/services/api";
import { EnrollmentCodes } from "./EnrollmentCodes";
import { devices, type PendingDevice } from "../../../src/services/devices";
import { commandDispatchNotice, conflictingCommand, deviceOperations, deviceOperationsKeys as keys, devicePresenceNotice, deviceReviewError, formatCompletionCommandProgress, formatDeviceLockState, formatElapsed, refreshDeviceReview } from "../services/device-operations";
import { useAuth as useBackendAuth } from "../../../src/contexts/AuthContext";
import { commands } from "../../../src/services/commands";
import { clientUpdates, formatPackageSize } from "../../../src/services/client-updates";
import { readApiError } from "../../../src/services/api-error";
import { isDisruptivePowerCommand, powerSessionRestriction, usePowerSessionState } from "../../../src/services/operational-state";
import type { AuditLog, Device, DeviceCommand, GamingSession } from "../../../src/types";

type RegistrationFilter = "APPROVED" | "ALL" | "PENDING" | "REJECTED" | "REVOKED";
type PresenceFilter = "ALL" | "ONLINE" | "OFFLINE";
type SessionFilter = "" | "WITH_SESSION" | "ACTIVE" | "PAUSED" | "CREATED" | "NO_SESSION";

const unsupported = "Not supported by the server yet";
const unresolvedCommandStatuses = new Set(["PENDING", "DISPATCHED", "ACKNOWLEDGED", "SCHEDULED"]);
const time = (value?: string | null) => value ? new Date(value).toLocaleString() : "Unavailable";
const presence = (device: Device) => device.isOnline ? "Online" : "Offline";
const searchDevice = (device: Device | PendingDevice, term: string, session?: GamingSession) => {
  const query = term.trim().toLowerCase();
  if (!query) return true;
  return [device.displayName, device.deviceCode, device.hostname, device.id, session?.id, session?.customerName]
    .some(value => value?.toLowerCase().includes(query));
};

export function usePendingDevices({ enabled = true, announce = false } = {}) {
  const query = useQuery({ queryKey: keys.pending, enabled, queryFn: ({ signal }) => deviceOperations.pending(signal), refetchInterval: 15000, retry: false });
  const notify = useToasts(s => s.notify);
  const seen = useRef<Set<string>>();
  useEffect(() => {
    if (!announce || !query.data) return;
    if (seen.current && query.data.some(device => !seen.current?.has(device.id))) {
      notify("New device waiting for approval");
    }
    seen.current = new Set(query.data.map(device => device.id));
  }, [announce, notify, query.data]);
  return query;
}

function useDevices(enabled = true) {
  return useQuery({ queryKey: keys.devices, enabled, queryFn: () => devices.list(), refetchInterval: 15000, retry: false });
}

function useCanManage() {
  const role = useAuth(s => s.user?.role);
  return role === "Owner" || role === "Manager";
}

/** The server gives the business-wide audit feed to the Owner only. */
function useCanReadAudit() {
  return useAuth(s => s.user?.role) === "Owner";
}

export function ApiFailure({ error, retry, announce = true, message, retryLabel = "Retry" }: {
  error: unknown; retry?: () => void; announce?: boolean; message?: string; retryLabel?: string;
}) {
  const info = readApiError(error);
  const detail = message ?? info.message;
  const notify = useToasts(s => s.notify);
  useEffect(() => {
    if (announce) notify(detail);
  }, [announce, error, detail, notify]);
  async function copy(id: string) {
    try {
      await navigator.clipboard.writeText(id);
      notify("Correlation ID copied.");
    } catch {
      notify("Could not copy the correlation ID.");
    }
  }
  return <div className="panel device-error" role="alert">
    <strong>{detail}</strong>
    {info.correlationId && <small className="row">Correlation ID {info.correlationId}
      <button className="secondary" onClick={() => void copy(info.correlationId!)}>Copy</button>
    </small>}
    {retry && <button className="secondary" onClick={retry}>{retryLabel}</button>}
  </div>;
}

function LoadState({ query, announce = true, loadingMessage }: {
  query: { isError: boolean; isPending: boolean; error: unknown; refetch: () => unknown };
  announce?: boolean;
  loadingMessage?: string;
}) {
  if (query.isError) return <ApiFailure error={query.error} retry={() => void query.refetch()} announce={announce} />;
  if (query.isPending) {
    return <>
      {loadingMessage && <p role="status">{loadingMessage}</p>}
      <QueryState />
    </>;
  }
  return null;
}

function InventoryState({ query }: { query: ReturnType<typeof useDevices> }) {
  const notice = devicePresenceNotice(query.isError, query.data !== undefined);
  return <>
    {notice && <p role="status">{notice}</p>}
    <LoadState query={query} announce={false} loadingMessage="Loading devices…" />
  </>;
}

function Unavailable({ children, title = unsupported }: { children: ReactNode; title?: string }) {
  return <span className="device-unavailable" tabIndex={0} title={title} aria-disabled="true"
    aria-label={typeof children === "string" ? children + ". " + title : title}>{children}</span>;
}

function AuditTable({ entries }: { entries: AuditLog[] }) {
  if (!entries.length) return <EmptyState title="No audit entries" detail="No matching entries in the latest records." />;
  return <DataTable rows={entries.map(entry => ({ ...entry, id: String(entry.id) }))} columns={[
    { label: "Time", value: entry => time(entry.occurredAt) },
    { label: "Action", value: entry => entry.action },
    { label: "Requested by", value: entry => entry.username ?? "Unavailable" },
    { label: "Target", value: entry => entry.targetId ?? "Unavailable" },
    { label: "Details", value: entry => entry.details ?? "" },
  ]} />;
}

const commandProgress = new Map([
  ["PENDING", "Command queued."],
  ["DISPATCHED", "Dispatch attempted. Waiting for a device outcome."],
  ["SUCCEEDED", "Execution result confirmed by agent."],
  ["FAILED", "Command execution failed."],
  ["EXPIRED", "Command expired before an execution result was recorded."],
  ["REJECTED", "Command was rejected by the device or server."],
  ["UNSUPPORTED", "Command is not supported on the target device."],
  ["SCHEDULED", "Power action scheduled. Physical completion is unconfirmed."],
  ["UNKNOWN", "Execution outcome is unconfirmed."],
]);

function commandLifecycleLabel(status: string, acknowledgedAt?: string | null) {
  switch (status) {
    case "PENDING": return "QUEUED";
    case "DISPATCHED": return "DISPATCHED (awaiting receipt)";
    case "ACKNOWLEDGED": return acknowledgedAt ? "DELIVERED" : "ACKNOWLEDGED (unverified receipt)";
    case "SUCCEEDED": return "APPLIED";
    case "FAILED": return "FAILED";
    case "EXPIRED": return "EXPIRED";
    case "SCHEDULED": return "SCHEDULED (physical completion unconfirmed)";
    default: return status;
  }
}

function commandProgressText(status: string, acknowledgedAt?: string | null) {
  if (status === "ACKNOWLEDGED") {
    return acknowledgedAt ? "Agent receipt confirmed. Waiting for the execution outcome."
      : "Acknowledgement recorded without verified Agent receipt.";
  }
  return commandProgress.get(status);
}

function CommandTimestamp({ value }: { value?: string | null }) {
  const timestamp = value ? Date.parse(value) : NaN;
  if (!Number.isFinite(timestamp)) return <>Unavailable</>;
  return <time dateTime={value ?? undefined}>{new Date(timestamp).toLocaleString()}</time>;
}

function CommandResultPayload({ payload }: { payload?: string | null }) {
  if (typeof payload !== "string" || !payload.trim()) return <>Unavailable</>;
  let formatted: string;
  try {
    formatted = JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return <><small>Raw result text</small><pre>{payload}</pre></>;
  }
  return <pre>{formatted}</pre>;
}

type CommandEvidenceFields = Partial<Pick<DeviceCommand,
  "requestedAt" | "dispatchedAt" | "acknowledgedAt" | "completedAt" | "expiresAt" | "resultPayload">>;

function CommandEvidence({ command }: { command: CommandEvidenceFields }) {
  return <details>
    <summary>Execution evidence</summary>
    <dl className="device-details">
      <div><dt>Requested at</dt><dd><CommandTimestamp value={command.requestedAt} /></dd></div>
      <div><dt>Dispatched at</dt><dd><CommandTimestamp value={command.dispatchedAt} /></dd></div>
      <div><dt>Agent acknowledged at</dt><dd><CommandTimestamp value={command.acknowledgedAt} /></dd></div>
      <div><dt>Outcome recorded at</dt><dd><CommandTimestamp value={command.completedAt} /></dd></div>
      <div><dt>Expires at</dt><dd><CommandTimestamp value={command.expiresAt} /></dd></div>
      <div><dt>Result payload</dt><dd><CommandResultPayload payload={command.resultPayload} /></dd></div>
    </dl>
  </details>;
}

export function HistoryTable({ history, deviceName }: { history: DeviceCommand[]; deviceName?: string }) {
  if (!history.length) return <EmptyState title="No command history" detail="Command results will appear here." />;
  return <DataTable rows={history} columns={[
    { label: "Device", value: () => deviceName || "Unavailable" },
    { label: "Command", value: command => command.commandType },
    { label: "Command ID", value: command => command.id, render: command => <code>{command.id}</code> },
    { label: "Status", value: command => command.commandStatus, render: command => <StatusBadge status={command.commandStatus} /> },
    { label: "Requested at", value: command => command.requestedAt, render: command => <CommandTimestamp value={command.requestedAt} /> },
    { label: "Requested by", value: command => command.requestedByUsername ?? "Unavailable" },
    { label: "Result", value: command => command.errorMessage ?? "", render: command => {
      // Session-completion locks have their own wording; other commands show Agent receipt vs execution.
      const progress = formatCompletionCommandProgress(command) ?? commandProgressText(command.commandStatus, command.acknowledgedAt);
      const lifecycle = commandLifecycleLabel(command.commandStatus, command.acknowledgedAt);
      return <>
        <div><small>Lifecycle: {lifecycle}</small></div>
        {command.errorMessage && <div>{command.errorMessage}</div>}
        {progress && (!command.errorMessage || command.commandStatus !== "FAILED") && <div>{progress}</div>}
        <CommandEvidence command={command} />
      </>;
    } },
  ]} />;
}

const commandHistoryIntervalMs = 3000;
// The backend expiry worker can persist the terminal result after expiresAt.
const commandExpiryGraceMs = 30_000;

type TrackedCommand = { commandId?: string | null; commandStatus?: string | null; expiresAt?: string | null };

function useHistory(id: string, poll = true, tracked?: TrackedCommand) {
  return useQuery({
    queryKey: [...keys.history, id],
    enabled: !!id,
    queryFn: () => commands.history(id),
    retry: false,
    refetchInterval: query => {
      if (!poll) return false;
      const now = Date.now();
      const awaitingOutcome = (command: TrackedCommand) =>
        !!command.commandStatus && unresolvedCommandStatuses.has(command.commandStatus) &&
        now < Date.parse(command.expiresAt ?? "") + commandExpiryGraceMs;
      const history = query.state.data ?? [];
      // A just-dispatched command may not be in history yet; keep polling until its row appears.
      if (tracked?.commandId && !history.some(command => command.id === tracked.commandId) && awaitingOutcome(tracked)) {
        return commandHistoryIntervalMs;
      }
      return history.some(awaitingOutcome) ? commandHistoryIntervalMs : false;
    },
  });
}

function DeviceDetails({ id, close }: { id: string; close: () => void }) {
  const canReadAudit = useCanReadAudit();
  const detail = useQuery({ queryKey: [...keys.devices, id], queryFn: () => devices.get(id), retry: false });
  const history = useHistory(id);
  const audit = useQuery({ queryKey: keys.audit, queryFn: () => devices.auditLog(100), enabled: canReadAudit, retry: false });
  const visibleAudit = audit.data?.filter(entry => entry.targetId === id || history.data?.some(command => command.id === entry.targetId)) ?? [];
  return <Drawer title={detail.data?.displayName ?? "Device details"} open onOpen={open => !open && close()}>
    <div className="stack device-operations">
      <LoadState query={detail} />
      {detail.data && <dl className="device-details">{Object.entries(detail.data).map(([field, value]) =>
        <div key={field}><dt>{field.replace(/([a-z])([A-Z])/g, "$1 $2")}</dt><dd>{value == null ? "Unavailable" :
          typeof value === "object" ? <pre>{JSON.stringify(value, null, 2)}</pre> : String(value)}</dd></div>)}</dl>}
      <h3>Recent commands</h3>
      <LoadState query={history} />
      {history.data && <HistoryTable history={history.data}
        deviceName={detail.data ? `${detail.data.displayName} (${detail.data.deviceCode})` : id} />}
      {canReadAudit && <><h3>Recent audit entries</h3><LoadState query={audit} />
        {audit.data && <AuditTable entries={visibleAudit} />}</>}
    </div>
  </Drawer>;
}

type Review = { kind: "approve" | "reject" | "rename" | "revoke" | "reenroll"; id: string; name: string; enrollmentRevision?: number };

function usePendingReviewPermissions() {
  const roles = useBackendAuth().user?.roles ?? [];
  const canReview = roles.includes("SUPER_ADMIN") || roles.includes("ADMIN");
  return { canReview, canRead: canReview || roles.includes("STAFF") };
}

function DeviceReviewDialog({ review, busy, error, close, submit, disabled = false, children }: {
  review: Review;
  busy: boolean;
  error: unknown;
  close: () => void;
  submit: () => void;
  disabled?: boolean;
  children?: ReactNode;
}) {
  const isPendingReview = review.kind === "approve" || review.kind === "reject";
  const unavailable = isPendingReview ? deviceReviewError(error) : undefined;
  const dialogTitles: Record<Review["kind"], string> = {
    approve: "Approve device",
    reject: "Reject device",
    rename: "Rename device",
    revoke: "Revoke device",
    reenroll: "Authorize re-enrollment",
  };
  return <Modal open title={dialogTitles[review.kind]} onOpen={open => !open && !busy && close()}>
    <form className="stack" onSubmit={event => { event.preventDefault(); if (!busy && !disabled && !unavailable) submit(); }}>
      <p>
        {review.kind === "revoke"
          ? `Revoke access for ${review.name}`
          : review.kind === "reject"
            ? `Reject enrollment for ${review.name}`
            : review.kind === "reenroll"
              ? `Authorize controlled re-enrollment for ${review.name}? Existing revoked credentials stay disabled, device history and station association remain intact, and explicit approval will still be required once the workstation submits a new identity.`
              : `Device: ${review.name}`}
      </p>
      {children}
      {unavailable ? <p role="alert">{unavailable}</p> : error != null && <ApiFailure error={error} />}
      <div className="row">
        <button className="primary" disabled={busy || disabled || !!unavailable}>{busy ? "Saving…" : "Confirm"}</button>
        <button type="button" className="secondary" disabled={busy} onClick={close}>Cancel</button>
      </div>
    </form>
  </Modal>;
}

export function PendingPcReviewPanel() {
  const { canRead, canReview } = usePendingReviewPermissions();
  const pending = usePendingDevices({ enabled: canRead });
  const inventory = useDevices(canRead);
  const cache = useQueryClient();
  const notify = useToasts(s => s.notify);
  const [review, setReview] = useState<Review>();
  const [error, setError] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const submitting = useRef(false);
  if (!canRead) return null;

  const byId = new Map(inventory.data?.map(device => [device.id, device]));
  const startReview = (kind: "approve" | "reject", device: PendingDevice) => {
    setError(undefined);
    setReview({ kind, id: device.id, name: `${device.displayName} (${device.deviceCode})`, enrollmentRevision: device.enrollmentRevision });
  };
  async function submit() {
    if (!canReview || !review || (review.kind !== "approve" && review.kind !== "reject") || submitting.current) return;
    if (!review.enrollmentRevision || !cache.getQueryData<PendingDevice[]>(keys.pending)?.some(device =>
      device.id === review.id && device.enrollmentRevision === review.enrollmentRevision)) {
      notify("The enrollment changed or is unavailable. Refresh the queue before reviewing.");
      setReview(undefined);
      await refreshDeviceReview(cache);
      return;
    }
    submitting.current = true;
    setBusy(true);
    setError(undefined);
    try {
      await deviceOperations.review(review.id, review.kind, review.enrollmentRevision);
      notify(review.kind === "approve" ? "Device approved." : "Device rejected.");
      await refreshDeviceReview(cache);
      setReview(undefined);
    } catch (failure) {
      setError(failure);
      await refreshDeviceReview(cache);
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  return <section className="panel stack device-operations" aria-label="Pending PC approvals">
    <h2>Pending PC approvals</h2>
    <LoadState query={pending} announce={false} />
    {inventory.isPending && <p role="status">Loading last-seen information…</p>}
    {inventory.isError && <ApiFailure error={inventory.error} retry={() => void inventory.refetch()} announce={false} />}
    {pending.data?.length === 0 && <EmptyState title="No pending devices" />}
    {pending.data && pending.data.length > 0 && <DataTable rows={pending.data} columns={[
      { label: "Device name", value: device => device.displayName },
      { label: "Device code", value: device => device.deviceCode },
      { label: "Hostname", value: device => device.hostname?.trim() || "Unavailable" },
      { label: "Last seen", value: device => {
        if (inventory.isFetching && inventory.data === undefined) return "Loading...";
        const inventoryDevice = byId.get(device.id);
        if (inventory.isError && !inventoryDevice) return "Could not load";
        if (!inventoryDevice) return "Unavailable";
        const value = inventoryDevice.status?.lastSeenAt?.trim();
        if (!value) return "No heartbeat recorded";
        const timestamp = new Date(value);
        return Number.isNaN(timestamp.getTime()) ? "Unavailable" : timestamp.toLocaleString();
      } },
      { label: "Registered", value: device => time(device.createdAt) },
    ]} actions={canReview ? device => <div className="row">
      {device.awaitingClientReenrollment
        ? <span className="device-muted">Awaiting client re-enrollment</span>
        : <button className="primary" disabled={busy || pending.isError} onClick={() => startReview("approve", device)}>Approve</button>}
      <button className="secondary" disabled={busy || pending.isError} onClick={() => startReview("reject", device)}>Reject</button>
    </div> : undefined} />}
    {review && <DeviceReviewDialog review={review} busy={busy} error={error} disabled={!canReview}
      close={() => setReview(undefined)} submit={() => void submit()} />}
  </section>;
}

type StationRecord = {
  id: string;
  branchId: string;
  code: string;
  displayName: string;
  stationType: string;
  isActive: boolean;
  deviceId: string | null;
};

export function DeviceApproval() {
  const pending = usePendingDevices();
  const inventory = useDevices();
  const stationsQuery = useQuery({
    queryKey: ["device-operations", "stations"],
    enabled: true,
    retry: false,
    queryFn: async () => {
      try {
        const res = await apiClient.get<StationRecord[]>("/stations");
        return Array.isArray(res?.data) ? res.data : [];
      } catch {
        return [] as StationRecord[];
      }
    },
  });
  const cache = useQueryClient();
  const notify = useToasts(s => s.notify);
  const canManage = useCanManage();
  const { canReview } = usePendingReviewPermissions();
  const [tab, setTab] = useState("Pending");
  const [filter, setFilter] = useState("All");
  const [search, setSearch] = useState("");
  const [details, setDetails] = useState("");
  const [review, setReview] = useState<Review>();
  const [assignTarget, setAssignTarget] = useState<Device>();
  const [selectedStationId, setSelectedStationId] = useState("");
  const [stationCode, setStationCode] = useState("");
  const [stationError, setStationError] = useState<string>();
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const submitting = useRef(false);
  const [reviewError, setReviewError] = useState<unknown>();
  const all = inventory.data ?? [];
  const stationList = stationsQuery.data ?? [];
  const stationByDevice = new Map<string, StationRecord>();
  for (const s of stationList) {
    if (s.deviceId && !stationByDevice.has(s.deviceId)) stationByDevice.set(s.deviceId, s);
  }
  const pendingRows = pending.data ?? [];
  const approved = all.filter(device => device.registrationStatus === "APPROVED");
  const archived = all.filter(device => ["REJECTED", "REVOKED"].includes(device.registrationStatus));
  const counts = [pendingRows.length, approved.length, archived.length, all.length];
  const displayed = (tab === "Approved" ? approved : tab === "All" ? all : archived).filter(device =>
    searchDevice(device, search) && (filter === "All" || presence(device) === filter));
  const cards = pendingRows.filter(device => searchDevice(device, search) && filter !== "Online");
  const startReview = (kind: Review["kind"], device: Device | PendingDevice) => {
    setReview({
      kind, id: device.id, name: device.displayName,
      enrollmentRevision: "enrollmentRevision" in device ? device.enrollmentRevision : undefined,
    });
    setName(kind === "rename" ? device.displayName : "");
    setReviewError(undefined);
  };
  async function submit() {
    if (!review || submitting.current) return;
    const isPendingReview = review.kind === "approve" || review.kind === "reject";
    const needsReviewPermission = isPendingReview || review.kind === "reenroll";
    if (!(needsReviewPermission ? canReview : canManage) || (review.kind === "rename" && !name.trim())) return;
    if (isPendingReview && (!review.enrollmentRevision || !cache.getQueryData<PendingDevice[]>(keys.pending)?.some(device =>
      device.id === review.id && device.enrollmentRevision === review.enrollmentRevision))) {
      notify("The enrollment changed or is unavailable. Refresh the queue before reviewing.");
      setReview(undefined);
      await refreshDeviceReview(cache);
      return;
    }
    submitting.current = true;
    setBusy(true);
    setReviewError(undefined);
    try {
      if (review.kind === "rename") {
        await devices.rename(review.id, name.trim());
      } else if (review.kind === "revoke") {
        await devices.revoke(review.id);
      } else if (review.kind === "reenroll") {
        await devices.authorizeReenrollment(review.id);
      } else {
        await deviceOperations.review(review.id, review.kind, review.enrollmentRevision);
        if (review.kind === "approve" && name.trim() && name.trim() !== review.name) {
          setReview({ ...review, kind: "rename" });
          notify("Device approved.");
          await devices.rename(review.id, name.trim());
        }
      }
      notify(review.kind === "approve" && name.trim() && name.trim() !== review.name ? "Device display name saved." : {
        approve: "Device approved.",
        reject: "Device rejected.",
        rename: "Device renamed.",
        revoke: "Device revoked.",
        reenroll: "Controlled re-enrollment authorized. Run registration or refresh the workstation, then approve it in Pending.",
      }[review.kind]);
      setReview(undefined);
    } catch (error) {
      setReviewError(error);
    } finally {
      if (isPendingReview || review.kind === "reenroll") {
        await refreshDeviceReview(cache);
        void cache.invalidateQueries({ queryKey: keys.audit });
      } else {
        void cache.invalidateQueries({ queryKey: ["device-operations"] });
      }
      submitting.current = false;
      setBusy(false);
    }
  }
  const tabs = ["Pending", "Approved", "Rejected and Revoked", "All"];
  return <section className="stack device-operations">
    <PageHeading title="Device approval" />
    {canManage && <EnrollmentCodes />}
    <div className="row device-filters" aria-label="Device views">{tabs.map((item, index) =>
      <button className={tab === item ? "primary" : "secondary"} key={item} aria-pressed={tab === item} onClick={() => setTab(item)}>
        {item} <span>{counts[index]}</span>
      </button>)}</div>
    <div className="row device-filters">
      <input aria-label="Search devices" placeholder="Search name, code, or hostname" value={search} onChange={event => setSearch(event.target.value)} />
      {["All", "Online", "Offline"].map(value => <button key={value} className={filter === value ? "primary" : "secondary"}
        aria-pressed={filter === value} onClick={() => setFilter(value)}>{value === "All" ? "Any presence" : value}</button>)}
    </div>
    {tab === "Pending" ? <LoadState query={pending} /> : <InventoryState query={inventory} />}
    {tab === "Pending" && pending.data && (cards.length ? <div className="device-card-grid">{cards.map(device => {
      const nic = device.networkInterfaces.find(item => item.isPrimary) ?? device.networkInterfaces[0];
      const minutes = Math.max(0, Math.floor((Date.now() - Date.parse(device.createdAt)) / 60000));
      return <article className="panel stack device-pending-card" key={device.id}>
        <div className="row spread"><h3>{device.displayName}</h3><StatusBadge status="Pending" /></div>
        <dl className="device-details">
          <div><dt>Hostname</dt><dd>{device.hostname ?? "Unavailable"}</dd></div>
          <div><dt>OS</dt><dd>Unavailable</dd></div>
          <div><dt>IP</dt><dd>{nic?.ipAddress ?? "Unavailable"}</dd></div>
          <div><dt>MAC</dt><dd>{nic?.macAddress ?? "Unavailable"}</dd></div>
          <div><dt>Agent version</dt><dd>{device.agentVersion ?? "Unavailable"}</dd></div>
          <div><dt>First seen</dt><dd>{minutes < 1 ? "Just now" : minutes + " min ago"}</dd></div>
        </dl>
        <div className="row">
          {canReview && <>
            <button className="primary" disabled={Boolean(device.awaitingClientReenrollment)} onClick={() => startReview("approve", device)}>Approve</button>
            <button className="secondary" onClick={() => startReview("reject", device)}>Reject</button>
          </>}
          <button className="secondary" onClick={() => setDetails(device.id)}>View details</button>
        </div>
        {device.awaitingClientReenrollment && <p className="device-muted">Re-enrollment authorized — awaiting workstation replacement key submission.</p>}
      </article>;
    })}</div> : <EmptyState title="No pending devices" detail="Devices matching these filters will appear here." />)}
    {tab !== "Pending" && inventory.data && <DataTable rows={displayed} columns={[
      { label: "Display name", value: device => device.displayName },
      { label: "Station", value: device => stationByDevice.get(device.id)?.code ?? (device.registrationStatus === "APPROVED" ? "Unassigned" : "None"), render: device => {
        const assigned = stationByDevice.get(device.id);
        return assigned ? <span>{assigned.displayName} ({assigned.code})</span>
          : device.registrationStatus === "APPROVED" ? <StatusBadge status="Unassigned" /> : <span className="device-muted">None</span>;
      } },
      { label: "Presence", value: presence, render: device => <span><i className={device.isOnline ? "device-dot online" : "device-dot"} />{presence(device)}</span> },
      { label: "Kiosk lock", value: device => formatDeviceLockState(device) },
      { label: "Registration", value: device => device.registrationStatus, render: device => <StatusBadge status={device.registrationStatus} /> },
      { label: "Last seen", value: device => time(device.status?.lastSeenAt) },
      { label: "Agent", value: device => device.agentVersion ?? "Unavailable" },
    ]} actions={device => <details className="device-row-actions">
      <summary>Actions</summary>
      <button className="secondary" onClick={() => setDetails(device.id)}>View details</button>
      {canManage && <button className="secondary" onClick={() => startReview("rename", device)}>Rename</button>}
      {canReview && device.registrationStatus === "APPROVED" && <button className="secondary" onClick={() => {
        const candidates = stationList.filter(s => (!device.branchId || s.branchId === device.branchId) && (!s.deviceId || s.deviceId === device.id));
        const matching = candidates.find(s => s.deviceId === device.id) ?? candidates.find(s => s.id === device.id) ?? candidates[0];
        setAssignTarget(device);
        setSelectedStationId(matching ? matching.id : "__new__");
        setStationCode(device.deviceCode);
        setStationError(undefined);
      }}>Assign to station</button>}
      {canManage && device.registrationStatus === "APPROVED" && <>
        <Link className="secondary" to={"/remote-commands?device=" + encodeURIComponent(device.id)}>Send command</Link>
        <button className="secondary" onClick={() => startReview("revoke", device)}>Revoke</button>
      </>}
      {canReview && (device.registrationStatus === "REVOKED" || device.registrationStatus === "REJECTED") && (
        <button className="primary" onClick={() => startReview("reenroll", device)}>Authorize re-enrollment</button>
      )}
      <Unavailable>Delete device</Unavailable>
    </details>} />}
    <p className="device-muted">Device deletion is unavailable to preserve financial and audit history.</p>
    {details && <DeviceDetails id={details} close={() => setDetails("")} />}
    {assignTarget && <Modal open title="Assign to station" onOpen={open => !open && !busy && setAssignTarget(undefined)}>
      <form className="stack" onSubmit={async event => {
        event.preventDefault();
        if (busy || !canReview) return;
        setBusy(true);
        setStationError(undefined);
        try {
          let targetStationId = selectedStationId;
          if (targetStationId === "__new__") {
            const branchId = assignTarget.branchId ?? stationList[0]?.branchId;
            if (!branchId) throw new Error("Branch ID is unavailable for station creation.");
            const created = (await apiClient.post<StationRecord>("/stations", {
              branchId,
              code: stationCode.trim() || assignTarget.deviceCode,
              displayName: assignTarget.displayName || stationCode.trim() || assignTarget.deviceCode,
            })).data;
            targetStationId = created.id;
          }
          await apiClient.put(`/stations/${encodeURIComponent(targetStationId)}/device`, { deviceId: assignTarget.id });
          notify(`Assigned ${assignTarget.displayName} to station.`);
          setAssignTarget(undefined);
          await Promise.all([
            cache.invalidateQueries({ queryKey: ["device-operations", "stations"] }),
            cache.invalidateQueries({ queryKey: keys.devices }),
            cache.invalidateQueries({ queryKey: ["cafe"] }),
          ]);
        } catch (failure) {
          setStationError(readApiError(failure).message);
        } finally {
          setBusy(false);
        }
      }}>
        <p>Link approved PC <strong>{assignTarget.displayName}</strong> ({assignTarget.deviceCode}) to an active station so customer sessions can start on it.</p>
        <FormField label="Station">
          <select value={selectedStationId} disabled={busy} onChange={event => setSelectedStationId(event.target.value)}>
            {stationList.filter(s => (!assignTarget.branchId || s.branchId === assignTarget.branchId) && (!s.deviceId || s.deviceId === assignTarget.id)).map(station => (
              <option key={station.id} value={station.id}>
                {station.displayName} ({station.code}){station.deviceId === assignTarget.id ? " — currently linked" : " — unassigned"}
              </option>
            ))}
            <option value="__new__">+ Create new station in this branch</option>
          </select>
        </FormField>
        {selectedStationId === "__new__" && <FormField label="New station code">
          <input value={stationCode} disabled={busy} onChange={event => setStationCode(event.target.value)} required />
        </FormField>}
        {stationError && <p role="alert">{stationError}</p>}
        <div className="row">
          <button className="primary" disabled={busy}>{busy ? "Assigning…" : "Confirm assignment"}</button>
          <button type="button" className="secondary" disabled={busy} onClick={() => setAssignTarget(undefined)}>Cancel</button>
        </div>
      </form>
    </Modal>}
    {review && <DeviceReviewDialog review={review} busy={busy} error={reviewError}
      disabled={review.kind === "rename" ? !name.trim() : (review.kind === "approve" || review.kind === "reject" || review.kind === "reenroll") && !canReview}
      close={() => setReview(undefined)} submit={() => void submit()}>
        {(review.kind === "approve" || review.kind === "rename") && <FormField label={review.kind === "approve" ? "Display name (optional)" : "Display name"}>
          <input value={name} onChange={event => setName(event.target.value)} />
        </FormField>}
    </DeviceReviewDialog>}
  </section>;
}

const catalog = [
  { type: "GET_STATUS", label: "Refresh status", description: "Request a fresh heartbeat.", icon: Activity },
  { type: "LOCK", label: "Lock", description: "Show the workstation lock screen.", icon: Lock, confirm: true },
  { type: "UNLOCK", label: "Unlock", description: "Dismiss an administrative lock during an active session.", icon: Unlock, confirm: true },
  { type: "PLAYER_MESSAGE", label: "Player message", description: "Display a counter message on the workstation.", icon: MessageSquare, confirm: true, needsPayload: "message" as const },
  { type: "ENTER_MAINTENANCE", label: "Enter maintenance", description: "Unlock for technician maintenance (no active session).", icon: Wrench, confirm: true },
  { type: "EXIT_MAINTENANCE", label: "Exit maintenance", description: "Exit maintenance mode and restore lock screen.", icon: Lock, confirm: true },
  { type: "REFRESH_CONFIGURATION", label: "Refresh configuration", description: "Sync approved games catalog and branding.", icon: RefreshCw, confirm: true },
  { type: "LAUNCH_GAME", label: "Launch game", description: "Launch an approved catalog game during an active session.", icon: Gamepad2, confirm: true, needsPayload: "game" as const },
  { type: "CLOSE_APPROVED_APPLICATION", label: "Close approved app", description: "Close an approved running game or app.", icon: XCircle, confirm: true, needsPayload: "app" as const },
  { type: "UPDATE_CLIENT", label: "Update client", description: "Deploy a signed client setup update package.", icon: Download, confirm: true, needsPayload: "update" as const },
  { type: "RESTART", label: "Restart", description: "Restart Windows.", icon: RotateCw, confirm: true },
  { type: "SHUTDOWN", label: "Shut down", description: "Power off Windows.", icon: Power, confirm: true },
  { type: "SLEEP", label: "Sleep", description: "Suspend Windows.", icon: Moon, confirm: true },
  { type: "HIBERNATE", label: "Hibernate", description: "Hibernate Windows.", icon: Moon, confirm: true },
  { type: "WAKE", label: "Wake", description: "Send a Wake-on-LAN packet to the device.", icon: Radio, unavailable: false },
  ...[
    ["START_SESSION", "Start session"],
    ["PAUSE_SESSION", "Pause session"],
    ["RESUME_SESSION", "Resume session"],
    ["END_SESSION", "End session"],
    ["UPDATE_SESSION_TIMER", "Update session timer"],
  ].map(([type, label]) => ({ type, label, description: "Use Sessions to update the server's session state.", icon: Timer, unavailable: true })),
];
type CatalogCommand = (typeof catalog)[number];
type DispatchRow = Awaited<ReturnType<typeof commands.dispatchBulk>>[number] &
  Pick<CommandEvidenceFields, "requestedAt" | "expiresAt"> & { commandType?: string; name: string; online: boolean };

function supportsWake(device: Device) {
  return !Array.isArray(device.networkInterfaces) ||
    device.networkInterfaces.some(nic => nic.wolEnabled && nic.wolSupported !== false);
}

function dispatchFailure(error: unknown) {
  const response = isAxiosError<{ message?: string; title?: string; detail?: string; errors?: Record<string, string[]> }>(error) ? error.response : undefined;
  const validation = Object.values(response?.data?.errors ?? {}).flat().join(" ");
  const detail = response?.data?.message || validation || response?.data?.detail || response?.data?.title || readApiError(error).message;
  if (!response || response.status === 408 || response.status >= 500) {
    return `${detail} Dispatch could not be confirmed. Refresh command history to check the outcome before sending again.`;
  }
  return detail;
}

function DispatchTargetStatus({ row, poll }: { row: DispatchRow; poll: boolean }) {
  const history = useHistory(row.commandId ? row.deviceId : "", poll, row);
  const result = history.data?.find(command => command.id === row.commandId);
  const status = result?.commandStatus ?? row.commandStatus;
  const message = result ? result.errorMessage : row.message;
  const acknowledgedAt = result?.acknowledgedAt;
  const progress = status ? commandProgressText(status, acknowledgedAt) : undefined;
  const lifecycle = status ? commandLifecycleLabel(status, acknowledgedAt) : undefined;
  return <div className="device-result">
    <strong>{row.name}</strong>
    <span>{row.commandType}</span>
    <span>{row.online ? "Online at dispatch" : "Offline at dispatch"}</span>
    {status ? <StatusBadge status={status} /> : <span>No command status</span>}
    {lifecycle && <small>Lifecycle: {lifecycle}</small>}
    {row.commandId && <span>Command ID <code>{row.commandId}</code></span>}
    {message && <small role={!status || status === "FAILED" || status === "REJECTED" ? "alert" : undefined}>{message}</small>}
    {progress && (!message || status !== "FAILED") && <small>{progress}</small>}
    {row.commandId && <CommandEvidence command={result ?? row} />}
    {history.isError && <button className="secondary" onClick={() => void history.refetch()}>Retry status</button>}
  </div>;
}

export function RemoteCommands() {
  const notify = useToasts(s => s.notify);
  const inventory = useDevices();
  const [params] = useSearchParams();
  const preselect = params.get("device") ?? "";
  const [selected, setSelected] = useState<string[]>(preselect ? [preselect] : []);
  const [search, setSearch] = useState("");
  const [statusFilter, setStatusFilter] = useState<RegistrationFilter>("APPROVED");
  const [presenceFilter, setPresenceFilter] = useState<PresenceFilter>("ALL");
  const [sessionFilter, setSessionFilter] = useState<SessionFilter>("");
  const [reason, setReason] = useState("");
  const [payloadText, setPayloadText] = useState("");
  const [updateVersion, setUpdateVersion] = useState("");
  const [uploading, setUploading] = useState(false);
  const [uploadMessage, setUploadMessage] = useState("");
  const [tab, setTab] = useState("Commands");
  const [confirmation, setConfirmation] = useState<{ command: CatalogCommand; targets: Device[] }>();
  const [result, setResult] = useState<DispatchRow[]>([]);
  const [resultOpen, setResultOpen] = useState(false);
  const [dispatchError, setDispatchError] = useState<unknown>();
  const [powerCheckError, setPowerCheckError] = useState("");
  const [busy, setBusy] = useState(false);
  const dispatching = useRef(false);
  const canManage = useCanManage();
  const backendRoles = useBackendAuth().user?.roles ?? [];
  const canUploadUpdates = backendRoles.includes("SUPER_ADMIN");
  const updateDialogOpen = confirmation?.command.type === "UPDATE_CLIENT";
  const updatePackages = useQuery({ queryKey: ["client-updates", "packages"], enabled: updateDialogOpen, queryFn: ({ signal }) => clientUpdates.list(signal), retry: false });
  const cache = useQueryClient();
  const historyDevice = selected.length === 1 ? selected[0] : "";
  const history = useHistory(historyDevice, true, result.find(row => row.deviceId === historyDevice));
  const canReadAudit = useCanReadAudit();
  const audit = useQuery({ queryKey: keys.audit, queryFn: () => devices.auditLog(100), enabled: canReadAudit && tab === "Activity", retry: false });
  const all = Array.isArray(inventory.data) ? inventory.data.filter(device => !!device) : [];
  const approvedDevices = all.filter(device => device.registrationStatus === "APPROVED");
  const targets = all.filter(device => selected.includes(device.id) && device.registrationStatus === "APPROVED");
  const historyTarget = all.find(device => device.id === historyDevice);
  const wakeSupported = targets.some(supportsWake);
  const supportedCommands = catalog.filter(command => !command.unavailable && (command.type !== "WAKE" || wakeSupported));
  const powerState = usePowerSessionState(tab === "Commands");
  const sessionByDevice = new Map<string, GamingSession>();
  if (powerState.isSuccess) {
    for (const session of powerState.data.sessions) {
      if (["CREATED", "ACTIVE", "PAUSED"].includes(session.sessionStatus) && !sessionByDevice.has(session.deviceId)) {
        sessionByDevice.set(session.deviceId, session);
      }
    }
  }
  const nowMs = Date.now();
  const inFlightByType = new Map<string, DeviceCommand>();
  if (targets.length === 1 && history.data) {
    for (const entry of history.data) {
      if (unresolvedCommandStatuses.has(entry.commandStatus) &&
        Date.parse(entry.expiresAt) > nowMs &&
        !inFlightByType.has(entry.commandType)) {
        inFlightByType.set(entry.commandType, entry);
      }
    }
  }
  // Elapsed times, and buttons held by a command that expires while the page is open, follow the clock.
  const commandsRunning = targets.length === 1 && inFlightByType.size > 0;
  const [, setClock] = useState(0);
  useEffect(() => {
    if (!commandsRunning) return;
    const timer = setInterval(() => setClock(tick => tick + 1), 1000);
    return () => clearInterval(timer);
  }, [commandsRunning]);
  const offlineTargets = targets.filter(target => !target.isOnline);
  const online = presenceFilter === "ONLINE";
  const approved = statusFilter === "APPROVED";
  const hasActiveFilters = search.trim() !== "" || statusFilter !== "APPROVED" || presenceFilter !== "ALL" || sessionFilter !== "";
  const resetFilters = () => {
    setSearch("");
    setStatusFilter("APPROVED");
    setPresenceFilter("ALL");
    setSessionFilter("");
  };
  const powerRestriction = inventory.isError || powerState.isError
    ? `Power command eligibility could not be verified. ${readApiError(inventory.isError ? inventory.error : powerState.error).message}`
    : !inventory.isSuccess || !Array.isArray(inventory.data) || inventory.isStale || !powerState.isSuccess || !powerState.isFetchedAfterMount || powerState.isStale
      ? "Checking current device and session state before enabling power commands."
      : targets.length !== selected.length ? "Power commands require approved target devices."
        : powerSessionRestriction(powerState.data, targets);
  const sessionFilterPending = !!sessionFilter && powerState.isPending;
  const sessionFilterFailed = !!sessionFilter && powerState.isError;
  const visible = all.filter(device => {
    const activeSession = sessionByDevice.get(device.id);
    if (!searchDevice(device, search, activeSession)) return false;
    if (presenceFilter === "ONLINE" && !device.isOnline) return false;
    if (presenceFilter === "OFFLINE" && device.isOnline) return false;
    if (statusFilter !== "ALL" && device.registrationStatus !== statusFilter) return false;
    if (sessionFilter) {
      if (!powerState.isSuccess) return false;
      if (sessionFilter === "NO_SESSION") return !activeSession;
      if (sessionFilter === "WITH_SESSION") return !!activeSession;
      return activeSession?.sessionStatus === sessionFilter;
    }
    return true;
  });

  useEffect(() => { setSelected(preselect ? [preselect] : []); }, [preselect]);

  function toggle(id: string) {
    setSelected(ids => ids.includes(id) ? ids.filter(other => other !== id) : [...ids, id].slice(0, 50));
  }

  async function uploadPackage(file: File | undefined) {
    if (!file) return;
    setUploading(true);
    setUploadMessage("");
    try {
      const stored = await clientUpdates.upload(file);
      await updatePackages.refetch();
      setUpdateVersion(stored.version);
      setUploadMessage(stored.eligible ? `Version ${stored.version} is stored and ready to send.` : `Version ${stored.version} is stored but cannot be sent: ${stored.blocker ?? "not eligible"}`);
    } catch (error) {
      setUploadMessage(readApiError(error).message);
    } finally {
      setUploading(false);
    }
  }

  function commandBlockReason(command: CatalogCommand) {
    if (command.type === "ENTER_MAINTENANCE" && targets.length === 1 && targets[0].isMaintenance) {
      return "This PC is already in maintenance. Use Exit maintenance when the work is finished.";
    }
    if (isDisruptivePowerCommand(command.type) && powerRestriction) return powerRestriction;
    const active = targets.length === 1 ? inFlightByType.get(command.type) : undefined;
    if (active) {
      return `A ${command.label} command is already ${commandLifecycleLabel(active.commandStatus, active.acknowledgedAt)}. Wait for completion or expiry before dispatching again.`;
    }
    // Several targets are judged one by one by the server, so a busy PC never blocks the others.
    const running = targets.length === 1 ? conflictingCommand([...inFlightByType.values()], command.type, nowMs) : undefined;
    if (running) return `Wait for the ${running.commandType} command on this PC to finish before sending ${command.label}.`;
    return null;
  }

  async function dispatch(command: CatalogCommand, chosen: Device[]) {
    if (!canManage || !chosen.length || chosen.length > 50 || dispatching.current || command.unavailable) return;
    if (commandBlockReason(command)) return;
    const power = isDisruptivePowerCommand(command.type);
    dispatching.current = true;
    setBusy(true);
    setDispatchError(undefined);
    setPowerCheckError("");
    let dispatchAttempted = false;
    try {
      if (power) {
        const [currentDevices, currentSessions] = await Promise.all([
          inventory.refetch({ throwOnError: true }), powerState.refetch({ throwOnError: true }),
        ]);
        const availableDevices = currentDevices.data;
        if (!Array.isArray(availableDevices) || !currentSessions.data) throw new Error("The server returned incomplete device or session state.");
        if (chosen.some(target => !availableDevices.some(device => device?.id === target.id && device.registrationStatus === "APPROVED"))) {
          throw new Error("A selected device is no longer approved for power commands.");
        }
        const restriction = powerSessionRestriction(currentSessions.data, chosen);
        if (restriction) throw new Error(restriction);
      }
      if (chosen.length === 1 && command.type !== "WAKE") {
        const latestHistory = await history.refetch();
        const duplicate = latestHistory.data?.find(entry =>
          entry.commandType === command.type &&
          unresolvedCommandStatuses.has(entry.commandStatus) &&
          Date.parse(entry.expiresAt) > Date.now());
        if (duplicate) {
          throw new Error(`A ${command.label} command is already ${commandLifecycleLabel(duplicate.commandStatus, duplicate.acknowledgedAt)}. Refresh history before sending again.`);
        }
        const running = conflictingCommand(latestHistory.data ?? [], command.type, Date.now());
        if (running) throw new Error(`Wait for the ${running.commandType} command on this PC to finish before sending ${command.label}.`);
      }
      let payloadJson: string | undefined;
      if (command.type === "PLAYER_MESSAGE") {
        const msg = payloadText.trim() || reason.trim();
        if (!msg) throw new Error("Enter a message to send to the workstation.");
        payloadJson = JSON.stringify({ message: msg });
      } else if (command.type === "LAUNCH_GAME") {
        const gameId = payloadText.trim();
        if (!gameId) throw new Error("Enter the Game UUID to launch.");
        payloadJson = JSON.stringify({ gameId });
      } else if (command.type === "CLOSE_APPROVED_APPLICATION") {
        const target = payloadText.trim() || reason.trim();
        if (!target) throw new Error("Enter an approved executable path, game ID, or title.");
        payloadJson = JSON.stringify({ target, executablePath: target, title: target });
      } else if (command.type === "UPDATE_CLIENT") {
        // Only a release the server has stored and validated is sent. The server adds the download address and the SHA-256.
        const chosenPackage = updatePackages.data?.find(item => item.version === updateVersion);
        if (!chosenPackage) throw new Error("Choose an update package from the list.");
        if (!chosenPackage.eligible) throw new Error(chosenPackage.blocker || "This package cannot be sent to gaming PCs.");
        payloadJson = JSON.stringify({ packageVersion: chosenPackage.version });
      }
      dispatchAttempted = true;
      setResult([]);
      const details = await deviceOperations.dispatch(chosen.map(device => device.id), command.type, reason.trim() || undefined, payloadJson);
      setResult(details.map(row => {
        const device = chosen.find(target => target.id === row.deviceId);
        return { ...row, commandType: command.type, expiresAt: row.expiresAt ?? undefined, name: device?.displayName ?? row.deviceId, online: !!device?.isOnline };
      }));
      setResultOpen(chosen.length > 1);
      if (chosen.length > 1) {
        notify("Bulk dispatch results received.");
      } else {
        notify(commandDispatchNotice(command.type, details[0]?.commandStatus, details[0]?.message));
      }
    } catch (error) {
      if (dispatchAttempted) setDispatchError(error);
      else setPowerCheckError(readApiError(error).message);
    } finally {
      dispatching.current = false;
      setConfirmation(undefined);
      setBusy(false);
      if (dispatchAttempted) {
        void cache.invalidateQueries({ queryKey: keys.history });
        void cache.invalidateQueries({ queryKey: keys.audit });
      }
    }
  }

  return <section className="stack device-operations">
    <PageHeading title="Remote commands" />
    {canManage && <div className="row device-filters" aria-label="Command views">{["Commands", "Activity"].map(value =>
      <button className={tab === value ? "primary" : "secondary"} key={value} aria-pressed={tab === value} onClick={() => setTab(value)}>{value}</button>)}</div>}
    {tab === "Activity" && canManage ? !canReadAudit ? <p role="note">Activity history is available to the Owner. Command results are listed under Commands.</p>
      : <><LoadState query={audit} />{audit.data && <AuditTable entries={audit.data} />}</> : <>
      {dispatchError != null && <>
        <ApiFailure error={dispatchError} message={dispatchFailure(dispatchError)} announce={false}
          retryLabel="Refresh command history" retry={selected.length === 1 ? () => void history.refetch() : undefined} />
        {selected.length !== 1 && <p>Select one target device to view and refresh its command history.</p>}
      </>}
      <div className="device-command-layout">
        <aside className="panel stack">
          <h3>Target devices</h3>
          <input placeholder="Search devices or session ID" aria-label="Search devices" value={search} onChange={event => setSearch(event.target.value)} />
          <FormField label="Registration status">
            <select aria-label="Registration status" value={statusFilter} onChange={event => setStatusFilter(event.target.value as RegistrationFilter)}>
              <option value="APPROVED">Approved only</option>
              <option value="ALL">All statuses</option>
              <option value="PENDING">Pending</option>
              <option value="REJECTED">Rejected</option>
              <option value="REVOKED">Revoked</option>
            </select>
          </FormField>
          <FormField label="Connection state">
            <select aria-label="Connection state" value={presenceFilter} onChange={event => setPresenceFilter(event.target.value as PresenceFilter)}>
              <option value="ALL">All connection states</option>
              <option value="ONLINE">Online only</option>
              <option value="OFFLINE">Offline only</option>
            </select>
          </FormField>
          <FormField label="Session filter">
            <select aria-label="Session filter" value={sessionFilter} onChange={event => setSessionFilter(event.target.value as SessionFilter)}>
              <option value="">All session states</option>
              <option value="WITH_SESSION">Has active or reserved session</option>
              <option value="ACTIVE">Active session</option>
              <option value="PAUSED">Paused session</option>
              <option value="CREATED">Created / reserved session</option>
              <option value="NO_SESSION">No active session</option>
            </select>
          </FormField>
          <label><input type="checkbox" checked={online} onChange={event => setPresenceFilter(event.target.checked ? "ONLINE" : "ALL")} /> Online only</label>
          <label><input type="checkbox" checked={approved} onChange={event => setStatusFilter(event.target.checked ? "APPROVED" : "ALL")} /> Approved only</label>
          <div className="row device-filters">
            {canManage && <>
              <button className="secondary" onClick={() => setSelected(visible.filter(device => device.isOnline && device.registrationStatus === "APPROVED").slice(0, 50).map(device => device.id))}>Select all online</button>
              <button className="secondary" onClick={() => setSelected([])}>Clear</button>
            </>}
            <button type="button" className="secondary" disabled={!hasActiveFilters} onClick={resetFilters}>Reset filters</button>
          </div>
          <InventoryState query={inventory} />
          {sessionFilterPending && <p role="status">Loading server session state…</p>}
          {sessionFilterFailed && <ApiFailure error={powerState.error} retry={() => void powerState.refetch()} announce={false} />}
          {inventory.isSuccess && !sessionFilterPending && !sessionFilterFailed && !all.length &&
            <EmptyState title="No devices registered" detail="Approved and pending devices from the server will appear here." />}
          {inventory.isSuccess && !sessionFilterPending && !sessionFilterFailed && all.length > 0 && approvedDevices.length === 0 && !hasActiveFilters &&
            <EmptyState title="No approved devices" detail="Approve a pending device or switch Registration status to view non-approved devices." />}
          {inventory.isSuccess && !sessionFilterPending && !sessionFilterFailed && all.length > 0 && !(approvedDevices.length === 0 && !hasActiveFilters) && !visible.length && <div className="stack">
            <p>{sessionFilter && sessionFilter !== "NO_SESSION" && powerState.isSuccess && powerState.data.sessions.length === 0
              ? "No active sessions found on the server."
              : "No devices match these filters."}</p>
            <button type="button" className="secondary" onClick={resetFilters}>Reset filters</button>
          </div>}
          <div className="stack device-targets">
            {visible.map(device => {
              const deviceSession = sessionByDevice.get(device.id);
              return <label key={device.id} className="device-target">
                <input type={canManage ? "checkbox" : "radio"} name={canManage ? undefined : "history-device"}
                  disabled={busy || (canManage && (device.registrationStatus !== "APPROVED" || (selected.length >= 50 && !selected.includes(device.id))))}
                  checked={selected.includes(device.id)} onChange={() => canManage ? toggle(device.id) : setSelected([device.id])} />
                <span>{device.displayName}<small>{device.deviceCode} / {presence(device)} / {device.registrationStatus}{device.isMaintenance ? " / Maintenance" : ""}{device.adminLocked ? " / Locked by administrator" : ""}</small>
                  {deviceSession && <small>Session {deviceSession.sessionStatus} · {deviceSession.id}</small>}
                  <small>Last seen {time(device.status?.lastSeenAt)}</small></span>
              </label>;
            })}
          </div>
          {canManage && <small>{targets.length} selected / 50 maximum</small>}
        </aside>
        <div className="panel stack">
          <h3>Commands</h3>
          {canManage ? <>
            {powerCheckError && <p role="alert">{powerCheckError}</p>}
            {offlineTargets.length > 0 && <p role="status">
              {offlineTargets.length === 1
                ? `Agent is disconnected or offline on ${offlineTargets[0].displayName}. Non-Wake commands will queue (QUEUED / PENDING) until the agent reconnects.`
                : `${offlineTargets.length} selected devices are offline (agent disconnected). Non-Wake commands will queue (QUEUED / PENDING) until reconnect.`}
            </p>}
            {selected.length > 0 && powerRestriction && <div role="status">
              {powerRestriction}{" "}
              <button type="button" className="secondary" disabled={busy || inventory.isFetching || powerState.isFetching}
                onClick={() => { setPowerCheckError(""); void inventory.refetch(); void powerState.refetch(); }}>Refresh power command eligibility</button>
            </div>}
            {commandsRunning && <section aria-label="Commands in progress" className="stack">
              {[...inFlightByType.values()].map(cmd => <p key={cmd.id}>
                <strong>{cmd.commandType} on {targets[0].displayName}</strong>
                {" · "}{commandLifecycleLabel(cmd.commandStatus, cmd.acknowledgedAt)}
                {formatElapsed(cmd.requestedAt, nowMs) && ` · ${formatElapsed(cmd.requestedAt, nowMs)}`}
              </p>)}
              <small>Buttons that conflict with these commands stay disabled until each has a result or expires.</small>
            </section>}
            <FormField label="Reason (optional)"><input value={reason} disabled={busy} onChange={event => setReason(event.target.value)} /></FormField>
            {targets.length > 0 ? <div className="device-card-grid">{supportedCommands.map(command => {
              const blocked = commandBlockReason(command);
              return <button key={command.type} type="button" className="secondary device-command"
                aria-label={command.label} aria-describedby={`command-description-${command.type}`}
                title={blocked ?? undefined}
                disabled={busy || !!blocked}
                onClick={() => command.confirm || targets.length > 1 ? setConfirmation({ command, targets }) : void dispatch(command, targets)}>
                <command.icon size={18} /><span>{command.label}<small id={`command-description-${command.type}`}>{command.description}</small></span>
              </button>;
            })}</div> : <p role="status">
              {selected.length > 0
                ? "Selected device is not approved. Remote commands are unavailable for unapproved devices."
                : "Select an approved device to view supported remote commands."}
            </p>}
          </> : <p>You don't have permission to dispatch commands. Select a device to view its history.</p>}
          {result.length === 1 && <DispatchTargetStatus row={result[0]} poll={result[0].deviceId !== historyDevice} />}
        </div>
      </div>
      <div className="panel stack">
        <div className="row spread"><h3>Command history</h3>
          {historyDevice && dispatchError == null && <button type="button" className="secondary" disabled={history.isFetching}
            onClick={() => void history.refetch()}>Refresh history</button>}
          <Unavailable title="Cancellation is not supported by the agent">Cancellation unavailable</Unavailable></div>
        {selected.length === 1 ? <><LoadState query={history} loadingMessage="Loading command history…" />{history.data && <HistoryTable history={history.data}
          deviceName={historyTarget ? `${historyTarget.displayName} (${historyTarget.deviceCode})` : historyDevice} />}</>
          : result.length > 1 ? result.map(row => <DispatchTargetStatus key={row.deviceId} row={row} poll={!resultOpen} />)
            : <EmptyState title="No dispatch results" detail="Select a device to see its history, or send a batch to see results here." />}
      </div>
    </>}
    {confirmation && <Modal open title={confirmation.command.label} onOpen={open => !open && !busy && setConfirmation(undefined)}>
      <div className="stack"><p>Send {confirmation.command.label.toLowerCase()} to{" "}
        {confirmation.targets.length === 1
          ? `${confirmation.targets[0].displayName} (${confirmation.targets[0].deviceCode})`
          : `${confirmation.targets.length} devices (${confirmation.targets.map(target => `${target.displayName} (${target.deviceCode})`).join(", ")})`}?</p>
        {confirmation.command.type === "PLAYER_MESSAGE" && <FormField label="Message text">
          <input value={payloadText} disabled={busy} placeholder="Message for player at PC" onChange={event => setPayloadText(event.target.value)} />
        </FormField>}
        {confirmation.command.type === "LAUNCH_GAME" && <FormField label="Approved Game ID (UUID)">
          <input value={payloadText} disabled={busy} placeholder="xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx" onChange={event => setPayloadText(event.target.value)} />
        </FormField>}
        {confirmation.command.type === "CLOSE_APPROVED_APPLICATION" && <FormField label="Target game or executable name">
          <input value={payloadText} disabled={busy} placeholder="e.g. Valorant or Game UUID" onChange={event => setPayloadText(event.target.value)} />
        </FormField>}
        {confirmation.command.type === "UPDATE_CLIENT" && <>
          <FormField label="Client release">
            <select value={updateVersion} disabled={busy || updatePackages.isPending} onChange={event => setUpdateVersion(event.target.value)}>
              <option value="">{updatePackages.isPending ? "Loading releases…" : "Choose a release"}</option>
              {(updatePackages.data ?? []).map(item => <option key={item.version} value={item.version} disabled={!item.eligible}>
                {item.version} · {formatPackageSize(item.sizeBytes)} · {item.eligible ? "signed, approved" : "cannot be sent"}</option>)}
            </select>
          </FormField>
          {updatePackages.isError && <p role="alert">The release list could not be loaded. {readApiError(updatePackages.error).message}</p>}
          {updatePackages.isSuccess && !updatePackages.data.length && <p role="status">No client release has been uploaded yet.</p>}
          {(() => { const picked = updatePackages.data?.find(item => item.version === updateVersion);
            return picked && <p role="status">{picked.eligible
              ? `Signed by ${picked.signerSubject ?? "an approved publisher"}. SHA-256 ${picked.sha256.slice(0, 16)}… The PC re-checks the hash and the signature before installing.`
              : picked.blocker}</p>; })()}
          {canUploadUpdates && <FormField label="Upload a client release (GamingCafe.ClientSetup.exe)">
            <input type="file" accept=".exe" disabled={busy || uploading} onChange={event => { void uploadPackage(event.target.files?.[0]); event.target.value = ""; }} />
          </FormField>}
          {uploading && <p role="status">Uploading and checking the package…</p>}
          {uploadMessage && <p role="status">{uploadMessage}</p>}
        </>}
        {commandBlockReason(confirmation.command) && <p role="status">{commandBlockReason(confirmation.command)}</p>}
        <div className="row"><button className="secondary" disabled={busy} onClick={() => setConfirmation(undefined)}>Go back</button>
          <button className="primary" disabled={busy || !!commandBlockReason(confirmation.command)}
            onClick={() => void dispatch(confirmation.command, confirmation.targets)}>{busy ? "Dispatching…" : "Confirm dispatch"}</button></div></div>
    </Modal>}
    {resultOpen && <Modal open title="Bulk dispatch results" onOpen={setResultOpen}>
      <div className="stack">{result.map(row => <DispatchTargetStatus key={row.deviceId} row={row} poll={row.deviceId !== historyDevice} />)}</div>
    </Modal>}
  </section>;
}
