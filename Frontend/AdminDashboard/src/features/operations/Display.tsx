import { BrandLogo } from "../../../../shared-ui/src/BrandLogo";
import {
  ChartCard,
  localDate,
  PageHeading,
  QueryState,
  SessionTimer,
} from "../../../../shared-ui/src/ui";
import { useCafe } from "../../services/cafe";

export function Display() {
  const { data, isError, refetch } = useCafe();
  if (!data)
    return (
      <main className="standalone">
        <QueryState error={isError} retry={() => void refetch()} />
      </main>
    );
  return (
    <main className="standalone stack">
      <header className="row spread">
        <BrandLogo size="lg" showText />
        <button
          className="secondary"
          onClick={async () => {
            try {
              if (document.fullscreenElement) await document.exitFullscreen();
              else await document.documentElement.requestFullscreen();
            } catch {
              // The display remains available at its current size.
            }
          }}
        >
          Toggle full screen
        </button>
      </header>
      <PageHeading
        title={data.settings.business}
        description="Live cafe display"
      />
      <div className="two">
        <ChartCard title="Now playing">
          {data.sessions
            .filter((session) => session.state === "Active")
            .slice(0, 8)
            .map((session) => (
              <div className="row spread" key={session.id}>
                <span>
                  {data.stations.find(
                    (station) => station.id === session.station,
                  )?.name ?? session.station}
                </span>
                <SessionTimer ends={session.ends} />
              </div>
            ))}
        </ChartCard>
        <ChartCard title="Top players">
          {[...data.members]
            .sort((a, b) => b.points - a.points)
            .slice(0, 5)
            .map((member, index) => (
              <div className="row spread" key={member.id}>
                <span>
                  {index + 1}. {member.name.split(" ")[0]}
                </span>
                <strong>{member.points} points</strong>
              </div>
            ))}
        </ChartCard>
        <ChartCard title="Tournament leaderboard">
          {data.tournaments.flatMap((event) =>
            (event.results ?? [])
              .slice()
              .reverse()
              .slice(0, 3)
              .map((result, index) => (
                <div className="row spread" key={event.id + ":" + index}>
                  <span>
                    {index + 1}. {result}
                  </span>
                  <small>{event.name}</small>
                </div>
              )),
          )}
          {!data.tournaments.some((event) => event.results?.length) && (
            <p>Rankings appear when staff publish results.</p>
          )}
        </ChartCard>
        <ChartCard title="Upcoming tournaments">
          {data.tournaments
            .filter((event) => event.date >= localDate())
            .sort((a, b) => a.date.localeCompare(b.date))
            .slice(0, 5)
            .map((event) => (
              <div className="row spread" key={event.id}>
                <span>{event.name}</span>
                <small>{event.date}</small>
              </div>
            ))}
        </ChartCard>
        <ChartCard title="Announcements">
          <p>{data.settings.hours}</p>
          {data.settings.coupon && (
            <p>
              Use {data.settings.coupon} for {data.settings.discount}% off.
            </p>
          )}
        </ChartCard>
      </div>
    </main>
  );
}
