import { useState } from "react";
import {
  ChartCard,
  DataTable,
  FormField,
  PageHeading,
  Tabs,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import { roles, type Cafe, type Staff } from "../../../types";
export function StaffPage({ data }: { data: Cafe }) {
  const [edit, setEdit] = useState<Staff | null>(null);
  const { save, busy } = useCafeUpdate();
  return (
    <>
      <PageHeading
        title="Staff"
        description="Manage shifts and review attendance and access."
      />
      <Tabs
        items={[
          {
            label: "Roster & shifts",
            content: (
              <DataTable
                rows={data.staff}
                columns={[
                  { label: "Staff", value: (s) => s.name },
                  { label: "Role", value: (s) => s.role },
                  { label: "Shift", value: (s) => s.shift },
                  {
                    label: "Attendance",
                    value: (s) => (s.present ? "Checked in" : "Checked out"),
                  },
                ]}
                actions={(s) => (
                  <div className="row">
                    <button className="secondary" onClick={() => setEdit(s)}>
                      Edit shift
                    </button>
                    <button
                      className="secondary"
                      disabled={busy}
                      onClick={() =>
                        save(
                          (d) => {
                            const current = d.staff.find((r) => r.id === s.id);
                            if (current) current.present = !current.present;
                          },
                          s.name + (s.present ? " checked out" : " checked in"),
                        )
                      }
                    >
                      {s.present ? "Check out" : "Check in"}
                    </button>
                  </div>
                )}
              />
            ),
          },
          {
            label: "Permissions",
            content: (
              <div className="grid">
                {roles.map((role) => (
                  <ChartCard key={role} title={role}>
                    <ul className="activity">
                      {(role === "Owner"
                        ? [
                            "All café operations",
                            "Staff management",
                            "Reports",
                            "Business settings",
                          ]
                        : role === "Manager"
                          ? [
                              "All café operations",
                              "Staff management",
                              "Reports",
                            ]
                          : [
                              "Floor and sessions",
                              "POS and food orders",
                              "Members and bookings",
                            ]
                      ).map((item) => (
                        <li key={item}>{item}</li>
                      ))}
                    </ul>
                  </ChartCard>
                ))}
              </div>
            ),
          },
          {
            label: "Activity log",
            content: (
              <ChartCard title="Café activity">
                <ul className="activity">
                  {data.activity.map((message, index) => (
                    <li key={index}>{message}</li>
                  ))}
                </ul>
              </ChartCard>
            ),
          },
        ]}
      />
      {edit && (
        <RecordForm
          title={"Edit shift for " + edit.name}
          close={() => setEdit(null)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const s = d.staff.find((r) => r.id === edit.id);
                const role = roles.find((r) => r === v.role);
                if (s && role) {
                  s.shift = String(v.start) + "–" + String(v.end);
                  s.role = role;
                }
              },
              "Staff shift saved",
              () => setEdit(null),
            )
          }
        >
          <FormField label="Shift start">
            <input
              name="start"
              type="time"
              required
              defaultValue={edit.shift.split("–")[0]}
            />
          </FormField>
          <FormField label="Shift end">
            <input
              name="end"
              type="time"
              required
              defaultValue={edit.shift.split("–")[1]}
            />
          </FormField>
          <FormField label="Role">
            <select name="role" defaultValue={edit.role}>
              {roles.map((r) => (
                <option key={r}>{r}</option>
              ))}
            </select>
          </FormField>
        </RecordForm>
      )}
    </>
  );
}
