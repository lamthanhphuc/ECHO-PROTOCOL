"use client";

import { useId, useState, type FormEvent, type ReactNode } from "react";
import { TableFilterPopover } from "./table-filter-popover";
import { RecordTable } from "@/components/ui/record-table";
import { VietnamDateInput } from "@/components/ui/vietnam-date-input";
import { normalizeCalendarDate, validCalendarDate } from "@/lib/utils/vietnam-time";

type Scheduled = { id: string; state: string; startsAtUtc: string; endsAtUtc: string };
const noDates = { from: "", to: "" };
const dayMs = 24 * 60 * 60 * 1000;

export function TimedOfferList<T extends Scheduled>({ rows, title, empty, nameLabel, labels, columns, name, render }: {
  rows: T[]; title: string; empty: string; nameLabel: string; labels: Record<string, string>; columns: string[];
  name: (row: T) => string; render: (row: T) => ReactNode;
}) {
  const id = useId();
  const [search, setSearch] = useState("");
  const [state, setState] = useState("");
  const [dates, setDates] = useState(noDates);
  const [dateError, setDateError] = useState("");
  const [dateReset, setDateReset] = useState(0);
  const term = search.trim().toLocaleLowerCase("vi");
  const from = dates.from ? Date.parse(dates.from + "T00:00:00+07:00") : -Infinity;
  const to = dates.to ? Date.parse(dates.to + "T00:00:00+07:00") + dayMs : Infinity;
  const filtered = rows.filter(row => name(row).toLocaleLowerCase("vi").includes(term) && (!state || row.state === state)
    && Date.parse(row.startsAtUtc) < to && Date.parse(row.endsAtUtc) > from);
  const hasFilters = Boolean(term || state || dates.from || dates.to || dateError);

  function applyDates(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const next = { from: normalizeCalendarDate(String(data.get("from") ?? "")), to: normalizeCalendarDate(String(data.get("to") ?? "")) };
    if ([next.from, next.to].some(value => value && !validCalendarDate(value))) {
      setDateError("Nhập ngày hợp lệ theo DD/MM/YYYY.");
      return;
    }
    if (next.from && next.to && next.from > next.to) {
      setDateError("Ngày kết thúc khoảng lọc phải bằng hoặc sau ngày bắt đầu.");
      return;
    }
    setDates(next);
    setDateError("");
    event.currentTarget.closest<HTMLElement>("[popover]")?.hidePopover();
  }

  function filters(placement: string) {
    return {
      [nameLabel]: <TableFilterPopover id={id + placement + "-name"} label={nameLabel} active={Boolean(term)}>
        <label className="admin-field">Tìm theo tên
          <input type="search" className="input" value={search} onChange={event => setSearch(event.target.value)} />
        </label>
      </TableFilterPopover>,
      "Thời gian": <TableFilterPopover id={id + placement + "-dates"} label="Thời gian" active={Boolean(dates.from || dates.to)} error={Boolean(dateError)}>
        <form key={dateReset} onSubmit={applyDates} className="grid gap-2">
          <VietnamDateInput name="from" label="Từ ngày" value={dates.from} />
          <VietnamDateInput name="to" label="Đến ngày" value={dates.to} error={dateError} />
          <button type="submit" className="button button-secondary">Áp dụng bộ lọc</button>
        </form>
      </TableFilterPopover>,
      "Trạng thái": <TableFilterPopover id={id + placement + "-state"} label="Trạng thái" active={Boolean(state)}>
        <label className="admin-field">Trạng thái
          <select className="input" value={state} onChange={event => setState(event.target.value)}>
            <option value="">Tất cả</option>
            {Object.entries(labels).map(([key, label]) => <option value={key} key={key}>{label}</option>)}
          </select>
        </label>
      </TableFilterPopover>,
    };
  }

  if (!rows.length) return <p className="muted">{empty}</p>;
  const mobile = filters("-mobile");
  return <>
    <div className="mb-2 flex flex-wrap gap-2 md:hidden" aria-label="Bộ lọc danh sách">
      {mobile[nameLabel]}{mobile["Thời gian"]}{mobile["Trạng thái"]}
    </div>
    {hasFilters && <button type="button" className="admin-link mb-3 text-sm" onClick={() => {
      setSearch("");
      setState("");
      setDates(noDates);
      setDateError("");
      setDateReset(value => value + 1);
    }}>Xóa bộ lọc</button>}
    <RecordTable label={title} headings={[nameLabel, ...columns, "Thời gian", "Trạng thái", "Thao tác"]} headingControls={filters("-table")}>
      {filtered.map(render)}
    </RecordTable>
    {!filtered.length && <p className="muted mt-3" role="status">Không có kết quả phù hợp.</p>}
  </>;
}
