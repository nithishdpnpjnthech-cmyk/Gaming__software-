import {
  EmptyState,
  PageHeading,
  StatusBadge,
} from "../../../../../shared-ui/src/ui";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe } from "../../../types";
export function Notifications({ data }: { data: Cafe }) {
  const { save, busy } = useCafeUpdate();
  return (
    <>
      <PageHeading
        title="Notifications"
        description={
          data.notices.filter((n) => !n.read).length + " unread notifications"
        }
        actions={
          <button
            className="secondary"
            disabled={busy || data.notices.every((n) => n.read)}
            onClick={() =>
              save((d) => {
                for (const n of d.notices) n.read = true;
              }, "All notifications marked read")
            }
          >
            Mark all read
          </button>
        }
      />
      <div className="stack">
        {data.notices.length ? (
          data.notices.map((n) => (
            <article className="panel row spread" key={n.id}>
              <div>
                <h2>{n.title}</h2>
                <p>{n.detail}</p>
              </div>
              <div className="row">
                <StatusBadge status={n.read ? "Read" : "Unread"} />
                {!n.read && (
                  <button
                    disabled={busy}
                    className="secondary"
                    onClick={() =>
                      save((d) => {
                        const row = d.notices.find((r) => r.id === n.id);
                        if (row) row.read = true;
                      }, "Notification marked read")
                    }
                  >
                    Mark read
                  </button>
                )}
              </div>
            </article>
          ))
        ) : (
          <EmptyState title="No notifications" />
        )}
      </div>
    </>
  );
}
