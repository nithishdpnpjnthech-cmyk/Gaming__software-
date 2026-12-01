import { useState } from "react";
import {
  DataTable,
  FormField,
  PageHeading,
  StatusBadge,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import { stationTypes, type Cafe, type Game } from "../../../types";
export function Games({ data }: { data: Cafe }) {
  const [game, setGame] = useState<Game | null>(null);
  const { save, busy } = useCafeUpdate();
  return (
    <>
      <PageHeading
        title="Games library"
        description="Track installed games and deployment across station groups."
      />
      <DataTable
        rows={data.games}
        columns={[
          { label: "Game", value: (g) => g.name },
          { label: "Category", value: (g) => g.category },
          { label: "Station group", value: (g) => g.platform },
          {
            label: "Stations",
            value: (g) =>
              data.stations
                .filter((s) => s.type === g.platform)
                .map((s) => s.name)
                .join(", "),
            render: (g) =>
              data.stations.filter((s) => s.type === g.platform).length +
              " stations",
          },
          {
            label: "Status",
            value: (g) => g.status,
            render: (g) => <StatusBadge status={g.status} />,
          },
        ]}
        actions={(g) => (
          <button className="secondary" onClick={() => setGame(g)}>
            Edit deployment
          </button>
        )}
      />
      {game && (
        <RecordForm
          title={game.name}
          close={() => setGame(null)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const current = d.games.find((g) => g.id === game.id);
                const platform = stationTypes.find((t) => t === v.platform);
                if (current && platform) {
                  current.platform = platform;
                  current.status = String(v.status);
                }
              },
              "Game deployment saved",
              () => setGame(null),
            )
          }
        >
          <FormField label="Station group">
            <select name="platform" defaultValue={game.platform}>
              {stationTypes.map((t) => (
                <option key={t}>{t}</option>
              ))}
            </select>
          </FormField>
          <FormField label="Deployment status">
            <select name="status" defaultValue={game.status}>
              {["Installed", "Updating", "Unavailable"].map((s) => (
                <option key={s}>{s}</option>
              ))}
            </select>
          </FormField>
        </RecordForm>
      )}
    </>
  );
}
