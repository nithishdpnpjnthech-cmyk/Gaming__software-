import { apiClient } from "../../../../../src/services/api";
import { verifySessionAction } from "../../../../../src/services/session-actions";
import { useSessionAction } from "../../../services/live";
import { FormField, useClock } from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { hasLiveSessionTime, mayManageSessions } from "../../../services/sessions";
import type { Session } from "../../../types";

export function ExtendForm({
  session,
  close,
}: {
  session: Session;
  close: () => void;
}) {
  const { run, busy } = useSessionAction();
  const now = useClock();
  return (
    <RecordForm
      title="Extend session"
      close={() => { if (!busy) close(); }}
      busy={busy}
      disabled={!mayManageSessions() || !hasLiveSessionTime(session, now)}
      submit={(v) => {
        if (busy || !mayManageSessions() || !hasLiveSessionTime(session)) return;
        const additionalMinutes = Number(v.minutes);
        if (!Number.isInteger(additionalMinutes) || additionalMinutes < 1 || additionalMinutes > 480) return;
        const path = "/sessions/" + session.id + "/extend";
        void run(async () => {
          await verifySessionAction(session.id, "extend");
          return apiClient.post(path, { additionalMinutes });
        }, close, path);
      }}
    >
      <FormField label="Additional minutes">
        <input
          name="minutes"
          type="number"
          min="1"
          max="480"
          defaultValue="30"
          step="1"
          disabled={busy}
          required
        />
      </FormField>
      <p>Extending issues an unpaid invoice. Record payment separately in Billing.</p>
    </RecordForm>
  );
}
