import { useState } from "react";
import * as Popover from "@radix-ui/react-popover";
import { DayPicker } from "react-day-picker";
import "react-day-picker/style.css";
import { CalendarDays } from "lucide-react";
import { localDate } from "../../../../../shared-ui/src/ui";
export function ArenaSlot({
  value,
  onChange,
}: {
  value: string;
  onChange: (slot: string) => void;
}) {
  const [open, setOpen] = useState(false);
  const [day, setDay] = useState(() => new Date());
  const [time, setTime] = useState("");
  const [month, setMonth] = useState(day);
  const today = new Date();
  today.setHours(0, 0, 0, 0);
  const date = localDate(day);
  const slots = Array.from(
    { length: 48 },
    (_, i) =>
      String(Math.floor(i / 2)).padStart(2, "0") + ":" + (i % 2 ? "30" : "00"),
  ).filter((t) => Date.parse(date + "T" + t) > Date.now());
  const valid = !!time && Date.parse(date + "T" + time) > Date.now();
  function toggle(next: boolean) {
    if (next) {
      const [pickedDate, pickedTime] = value.split("T");
      const picked = pickedDate ? new Date(pickedDate + "T12:00") : new Date();
      setDay(picked);
      setMonth(picked);
      setTime(pickedTime ?? "");
    }
    setOpen(next);
  }
  return (
    <Popover.Root open={open} onOpenChange={toggle}>
      <Popover.Trigger className="secondary">
        <CalendarDays size={16} />
        {value
          ? new Date(value).toLocaleString("en-IN", {
              month: "short",
              day: "numeric",
              hour: "numeric",
              minute: "2-digit",
            })
          : "Live now · Choose slot"}
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Content
          align="end"
          sideOffset={8}
          collisionPadding={10}
          className="panel arena-calendar stack"
          aria-label="Choose a booking slot"
        >
          <DayPicker
            className="arena-day-picker"
            mode="single"
            required
            selected={day}
            onSelect={(selected) => {
              setDay(selected);
              setTime("");
            }}
            month={month}
            onMonthChange={setMonth}
            startMonth={today}
            disabled={{ before: today }}
          />
          <strong>Time slots</strong>
          <div className="arena-time-slots">
            {slots.length ? (
              slots.map((t) => (
                <button
                  className="secondary"
                  aria-pressed={t === time}
                  key={t}
                  onClick={() => setTime(t)}
                >
                  {t}
                </button>
              ))
            ) : (
              <small>No times left today.</small>
            )}
          </div>
          <div className="row spread">
            <button
              className="secondary"
              onClick={() => {
                onChange("");
                setOpen(false);
              }}
            >
              Live now
            </button>
            <button
              className="primary"
              disabled={!valid}
              onClick={() => {
                onChange(date + "T" + time);
                setOpen(false);
              }}
            >
              Apply slot
            </button>
          </div>
        </Popover.Content>
      </Popover.Portal>
    </Popover.Root>
  );
}
