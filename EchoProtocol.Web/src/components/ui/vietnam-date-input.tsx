"use client";

import { useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { formatCalendarDate, normalizeCalendarDate, validCalendarDate, vietnamDateTimeInput } from "@/lib/utils/vietnam-time";

const weekdays = ["T2", "T3", "T4", "T5", "T6", "T7", "CN"];
const months = Array.from({ length: 12 }, (_, index) => String(index + 1).padStart(2, "0"));

function calendarDay(value: string) {
  return new Date(value + "T00:00:00Z");
}

export function VietnamDateInput({ name, label, accessibleLabel = label, value = "", required, error }: {
  name: string; label: string; accessibleLabel?: string; value?: string; required?: boolean; error?: string;
}) {
  const id = useId();
  const field = useRef<HTMLInputElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const calendar = useRef<HTMLDivElement>(null);
  const focusAfterMove = useRef(false);
  const [active, setActive] = useState("");
  const [selected, setSelected] = useState("");
  const [today, setToday] = useState("");
  const iso = normalizeCalendarDate(value);
  const displayed = /^\d{4}-\d{2}-\d{2}$/.test(iso) ? iso.split("-").reverse().join("/") : value;
  const shown = active || "2000-01-01";
  const monthOfYear = shown.slice(0, 7);
  const month = monthOfYear.slice(5);
  const year = monthOfYear.slice(0, 4);
  const first = calendarDay(monthOfYear + "-01");
  const blanks = (first.getUTCDay() + 6) % 7;
  const last = calendarDay(monthOfYear + "-01");
  last.setUTCMonth(last.getUTCMonth() + 1, 0);

  useLayoutEffect(() => {
    if (!focusAfterMove.current) return;
    focusAfterMove.current = false;
    calendar.current?.querySelector<HTMLButtonElement>('button[data-day][tabindex="0"]')?.focus({ preventScroll: true });
  }, [active]);

  function openCalendar() {
    const popup = calendar.current;
    if (!popup || popup.matches(":popover-open")) return;
    const current = vietnamDateTimeInput(new Date().toISOString()).slice(0, 10);
    const entered = normalizeCalendarDate(field.current?.value ?? "");
    const date = validCalendarDate(entered) ? entered : "";
    setToday(current);
    setSelected(date);
    setActive(date || current);
    const rect = trigger.current?.parentElement?.getBoundingClientRect();
    if (!rect) return;
    const width = Math.min(300, window.innerWidth - 16);
    popup.style.left = `${Math.max(8, Math.min(rect.left, window.innerWidth - width - 8))}px`;
    popup.style.top = `${Math.max(8, Math.min(rect.bottom + 6, window.innerHeight - 8))}px`;
    requestAnimationFrame(() => {
      if (!popup.matches(":popover-open")) return;
      const availableBelow = window.innerHeight - rect.bottom - 14;
      const height = popup.offsetHeight;
      const top = height <= availableBelow ? rect.bottom + 6
        : rect.top - height - 6 >= 8 ? rect.top - height - 6 : window.innerHeight - height - 8;
      popup.style.top = `${Math.max(8, top)}px`;
      popup.querySelector<HTMLButtonElement>('button[data-day][tabindex="0"]')?.focus({ preventScroll: true });
    });
  }

  function chooseDay(date: string) {
    if (field.current) field.current.value = formatCalendarDate(date);
    calendar.current?.hidePopover();
    trigger.current?.focus({ preventScroll: true });
  }

  function shiftMonth(offset: number) {
    const destination = calendarDay(monthOfYear + "-01");
    destination.setUTCMonth(destination.getUTCMonth() + offset);
    const next = destination.toISOString().split("T")[0];
    if (validCalendarDate(next)) setActive(next);
  }

  function navigateDays(event: KeyboardEvent<HTMLButtonElement>, date: string) {
    const offsets: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 };
    const offset = offsets[event.key];
    if (!offset) return;
    event.preventDefault();
    const destination = calendarDay(date);
    destination.setUTCDate(destination.getUTCDate() + offset);
    const next = destination.toISOString().split("T")[0];
    if (validCalendarDate(next)) {
      focusAfterMove.current = true;
      setActive(next);
    }
  }

  const firstYear = Math.min(1900, Number(year));
  const lastYear = Math.max(2100, Number(year));
  return <div className="admin-field">
    <label htmlFor={id}>{label}</label>
    <div className="grid min-w-0 grid-cols-[minmax(0,1fr)_auto] gap-1">
      <input ref={field} id={id} className="input min-w-0 px-2" name={name}
        defaultValue={displayed}
        aria-label={accessibleLabel} aria-invalid={error ? true : undefined}
        aria-describedby={error ? id + "-error" : undefined}
        placeholder="DD/MM/YYYY" maxLength={10} autoComplete="off" required={required}
        onBlur={event => {
          const date = normalizeCalendarDate(event.currentTarget.value);
          if (validCalendarDate(date)) event.currentTarget.value = formatCalendarDate(date);
        }} />
      <button ref={trigger} type="button" className="button button-secondary min-w-14 px-2" onClick={openCalendar}
        popoverTarget={id + "-calendar"} aria-haspopup="dialog"
        aria-label={"Mở lịch · " + accessibleLabel}>Lịch</button>
    </div>
    <div id={id + "-calendar"} ref={calendar} popover="auto" role="dialog" aria-label={"Chọn ngày · " + accessibleLabel}
      className="admin-table-filter-popover select-none">
      {active && <>
        <div className="mb-3 grid grid-cols-[auto_minmax(0,1fr)_minmax(0,1fr)_auto] gap-1">
          <button type="button" className="button button-secondary px-2" aria-label="Tháng trước" onClick={() => shiftMonth(-1)}>‹</button>
          <select aria-label="Tháng" className="input min-w-0 px-1" value={month} onChange={event => setActive(year + "-" + event.target.value + "-01")}>
            {months.map(month => <option key={month} value={month}>{month}</option>)}
          </select>
          <select aria-label="Năm" className="input min-w-0 px-1" value={year} onChange={event => setActive(event.target.value + "-" + month + "-01")}>
            {Array.from({ length: lastYear - firstYear + 1 }, (_, index) => {
              const option = String(firstYear + index).padStart(4, "0");
              return <option key={option}>{option}</option>;
            })}
          </select>
          <button type="button" className="button button-secondary px-2" aria-label="Tháng sau" onClick={() => shiftMonth(1)}>›</button>
        </div>
        <div className="grid grid-cols-7">
          {weekdays.map(day => <span key={day} className="muted pb-1 text-center text-xs">{day}</span>)}
          {Array.from({ length: 42 }, (_, index) => {
            const day = index - blanks + 1;
            if (day < 1 || day > last.getUTCDate()) return <span key={index} />;
            const date = monthOfYear + "-" + String(day).padStart(2, "0");
            return <button key={index} type="button" data-day="" tabIndex={shown === date ? 0 : -1}
              aria-label={formatCalendarDate(date)} aria-pressed={selected === date}
              aria-current={today === date ? "date" : undefined}
              className={"h-9 rounded text-sm hover:bg-white/15 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[#ffb5ab]"
                + (selected === date ? " bg-[#87353a] font-bold" : today === date ? " ring-1 ring-inset ring-[#ad817c]" : "")}
              onKeyDown={event => navigateDays(event, date)} onClick={() => chooseDay(date)}>{day}</button>;
          })}
        </div>
        <div className="mt-2 flex justify-between border-t border-[var(--line)] pt-2 text-sm">
          <button type="button" className="admin-link" onClick={() => chooseDay(today)}>Hôm nay</button>
          <button type="button" className="admin-link" popoverTarget={id + "-calendar"} popoverTargetAction="hide">Đóng lịch</button>
        </div>
      </>}
    </div>
    {error && <p id={id + "-error"} role="alert" className="text-sm text-rose-300">{error}</p>}
  </div>;
}
