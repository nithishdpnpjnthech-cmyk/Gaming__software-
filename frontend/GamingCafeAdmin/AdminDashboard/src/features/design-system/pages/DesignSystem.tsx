import { useState } from "react";
import { Activity } from "lucide-react";
import {
  ChartCard,
  DataTable,
  Drawer,
  EmptyState,
  FormField,
  Modal,
  PageHeading,
  QueryState,
  SessionTimer,
  StatCard,
  StationCard,
  StatusBadge,
  Tabs,
} from "../../../../../shared-ui/src/ui";
import { useToasts } from "../../../../../shared-ui/src/store";
import type { Station, Status } from "../../../../../shared-ui/src/types";
const states: Status[] = [
  "Available",
  "In Use",
  "Reserved",
  "Maintenance",
  "Offline",
];
const stations: Station[] = states.map((status, index) => ({
  id: String(index),
  name: "PC " + (index + 1),
  type: "PC",
  status,
}));
export function DesignSystem() {
  const [modal, setModal] = useState(false);
  const [drawer, setDrawer] = useState(false);
  const [ends] = useState(() => Date.now() + 3600000);
  const notify = useToasts((s) => s.notify);
  return (
    <div className="stack">
      <PageHeading
        title="Design system"
        description="Shared controls, charts, feedback and café status indicators."
      />
      <div className="grid">
        <StatCard
          label="Active sessions"
          value={12}
          icon={<Activity size={19} />}
        />
        <ChartCard title="Session timer">
          <SessionTimer ends={ends} />
        </ChartCard>
      </div>
      <div className="grid">
        {stations.map((station) => (
          <StationCard
            key={station.id}
            station={station}
            onClick={() => setDrawer(true)}
          />
        ))}
      </div>
      <Tabs
        items={[
          {
            label: "Table",
            content: (
              <DataTable
                rows={stations}
                columns={[
                  { label: "Station", value: (r) => r.name },
                  {
                    label: "Status",
                    value: (r) => r.status,
                    render: (r) => <StatusBadge status={r.status} />,
                  },
                ]}
                actions={() => (
                  <button className="secondary" onClick={() => setDrawer(true)}>
                    View
                  </button>
                )}
              />
            ),
          },
          { label: "Loading", content: <QueryState /> },
          { label: "Empty", content: <EmptyState title="No sessions" /> },
        ]}
      />
      <div className="row">
        <button className="primary" onClick={() => setModal(true)}>
          Open modal
        </button>
        <button className="secondary" onClick={() => setDrawer(true)}>
          Open drawer
        </button>
        <button
          className="secondary"
          onClick={() => notify("Demo notification")}
        >
          Show toast
        </button>
      </div>
      <Modal title="Edit demo station" open={modal} onOpen={setModal}>
        <FormField label="Station name">
          <input defaultValue="PC 01" />
        </FormField>
      </Modal>
      <Drawer title="Station details" open={drawer} onOpen={setDrawer}>
        <StatusBadge status="Available" />
      </Drawer>
    </div>
  );
}
