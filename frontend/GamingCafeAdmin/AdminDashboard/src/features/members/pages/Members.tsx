import { useState } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";
import {
  DataTable,
  EmptyState,
  FormField,
  PageHeading,
  StatCard,
  money,
  localDate,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe } from "../../../types";
function Avatar({ name }: { name: string }) {
  return (
    <span className="avatar" aria-hidden="true">
      {name
        .trim()
        .split(/\s+/)
        .slice(0, 2)
        .map((part) => part[0])
        .join("")
        .toUpperCase()}
    </span>
  );
}
function Tier({ tier }: { tier: string }) {
  return (
    <span className="tier-badge" data-tier={tier}>
      {tier}
    </span>
  );
}
export function Members({ data }: { data: Cafe }) {
  const { id } = useParams();
  const [search] = useSearchParams();
  const [adding, setAdding] = useState(search.has("new"));
  const [topUp, setTopUp] = useState(false);
  const { save, busy } = useCafeUpdate();
  const member = data.members.find((m) => m.id === id);
  const weekly = new Map<string, number>();
  for (const session of data.sessions) {
    if (session.started >= Date.now() - 7 * 86400000)
      weekly.set(session.member, (weekly.get(session.member) ?? 0) + 1);
  }
  const regular = data.members.reduce<
    (typeof data.members)[number] | undefined
  >(
    (best, m) =>
      (weekly.get(m.id) ?? 0) > (weekly.get(best?.id ?? "") ?? 0) ? m : best,
    undefined,
  );
  const birthdays = data.members.filter(
    (m) => m.birthday?.slice(5) === localDate().slice(5),
  );
  if (!id)
    return (
      <>
        <PageHeading
          title="Members"
          description="Manage profiles, wallets and café access."
          actions={
            <button className="primary" onClick={() => setAdding(true)}>
              Add member
            </button>
          }
        />
        <div className="grid member-highlights">
          {regular && (
            <article className="panel row">
              <Avatar name={regular.name} />
              <div>
                <small>Regular of the week</small>
                <h3>{regular.name}</h3>
              </div>
              <Tier tier={regular.tier} />
            </article>
          )}
          {birthdays.length > 0 && (
            <article className="panel">
              <small>Birthdays today</small>
              <div className="row">
                {birthdays.map((m) => (
                  <span className="row" key={m.id}>
                    <Avatar name={m.name} />
                    {m.name}
                  </span>
                ))}
              </div>
            </article>
          )}
        </div>
        {adding && (
          <RecordForm
            title="Add member"
            close={() => setAdding(false)}
            busy={busy}
            submit={(v) =>
              save(
                (d) => {
                  const name = String(v.name).trim();
                  const phone = String(v.phone);
                  if (!name || !/^\d{10}$/.test(phone))
                    throw new Error("Enter a name and 10-digit phone number.");
                  if (d.members.some((m) => m.phone === phone))
                    throw new Error("A member already uses that phone number.");
                  const next =
                    Math.max(
                      1000,
                      ...d.members
                        .map((m) => Number(m.id.slice(1)))
                        .filter(Number.isFinite),
                    ) + 1;
                  d.members.unshift({
                    id: "M" + next,
                    name,
                    phone,
                    birthday: String(v.birthday) || undefined,
                    wallet: 0,
                    points: 0,
                    tier: "Bronze",
                    banned: false,
                    joined: Date.now(),
                  });
                },
                "Your new member is ready to play.",
                () => setAdding(false),
              )
            }
          >
            <FormField label="Full name">
              <input name="name" required />
            </FormField>
            <FormField label="Phone">
              <input name="phone" type="tel" pattern="[0-9]{10}" required />
            </FormField>
            <FormField label="Birthday (optional)">
              <input name="birthday" type="date" max={localDate()} />
            </FormField>
          </RecordForm>
        )}
        <DataTable
          rows={data.members}
          columns={[
            {
              label: "Member",
              value: (r) => r.name,
              render: (r) => (
                <span className="row">
                  <Avatar name={r.name} />
                  {r.name}
                </span>
              ),
            },
            { label: "ID", value: (r) => r.id },
            {
              label: "Tier",
              value: (r) => r.tier,
              render: (r) => <Tier tier={r.tier} />,
            },
            {
              label: "Wallet",
              value: (r) => r.wallet,
              render: (r) => money(r.wallet),
            },
            {
              label: "Access",
              value: (r) => (r.banned ? "Banned" : "Enabled"),
            },
          ]}
          actions={(r) => (
            <Link className="secondary" to={"/members/" + r.id}>
              View profile
            </Link>
          )}
        />
      </>
    );
  if (!member) return <EmptyState title="Member not found" />;
  return (
    <div className="stack">
      <Link className="accent" to="/members">
        All members
      </Link>
      <PageHeading
        title={member.name}
        description={member.id + " · " + member.phone}
        actions={
          <div className="row">
            <button
              className="secondary"
              disabled={busy}
              onClick={() =>
                save(
                  (d) => {
                    const current = d.members.find((m) => m.id === id);
                    if (current) current.banned = !current.banned;
                  },
                  member.banned ? "Member access restored" : "Member banned",
                )
              }
            >
              {member.banned ? "Unban" : "Ban member"}
            </button>
            <button className="primary" onClick={() => setTopUp(true)}>
              Top up wallet
            </button>
          </div>
        }
      />
      <div className="grid">
        <StatCard label="Wallet balance" value={money(member.wallet)} />
        <StatCard label="Loyalty points" value={member.points} />
        <StatCard label="Tier" value={<Tier tier={member.tier} />} />
        <StatCard label="Access" value={member.banned ? "Banned" : "Enabled"} />
      </div>
      <h2>Visit history</h2>
      <DataTable
        rows={data.sessions.filter((s) => s.member === id)}
        columns={[
          { label: "Session", value: (s) => s.id },
          {
            label: "Station",
            value: (s) =>
              data.stations.find((r) => r.id === s.station)?.name ?? s.station,
          },
          {
            label: "Visit date",
            value: (s) => s.started,
            render: (s) => new Date(s.started).toLocaleString("en-IN"),
          },
          {
            label: "Charge",
            value: (s) => s.amount,
            render: (s) => money(s.amount),
          },
        ]}
      />
      {topUp && (
        <RecordForm
          title="Top up member wallet"
          close={() => setTopUp(false)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const current = d.members.find((m) => m.id === id);
                if (!current) throw new Error("Member not found.");
                const amount = Number(v.amount);
                current.wallet =
                  Math.round((current.wallet + amount) * 100) / 100;
                current.points += Math.floor(amount / 10);
                current.tier =
                  current.points >= 1000
                    ? "Gold"
                    : current.points >= 500
                      ? "Silver"
                      : "Bronze";
              },
              "Wallet topped up",
              () => setTopUp(false),
            )
          }
        >
          <FormField label="Amount (₹)">
            <input
              name="amount"
              type="number"
              min="1"
              max="10000"
              step=".01"
              required
            />
          </FormField>
        </RecordForm>
      )}
    </div>
  );
}
