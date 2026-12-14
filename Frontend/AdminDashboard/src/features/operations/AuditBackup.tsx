import { Link } from "react-router-dom";
import {
  ChartCard,
  PageHeading,
} from "../../../../shared-ui/src/ui";
import type { Cafe } from "../../types";

export function AuditBackup({ data: _data }: { data: Cafe }) {
  return (
    <div className="stack">
      <PageHeading
        title="Audit & backup"
        description="Server backup is not available from this screen. Use the approved server backup procedure."
      />
      <ChartCard
        title="Backup"
        actions={
          <button
            className="primary"
            disabled
            title="Server database backup is unavailable from this screen."
          >
            Backup now
          </button>
        }
      >
        <p>
          Browser snapshots are not database backups. Contact the system administrator for a verified server backup.
        </p>
      </ChartCard>
      <ChartCard title="Administrative audit logs">
        <p>View audit events recorded by the server.</p>
        <Link className="secondary" to="/audit-logs">Open audit logs</Link>
      </ChartCard>
    </div>
  );
}
