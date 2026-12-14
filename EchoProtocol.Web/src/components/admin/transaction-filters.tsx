import type { ReactNode } from "react";
import Link from "next/link";
import { TableFilterPopover } from "@/components/admin/table-filter-popover";
import type { TransactionPath } from "@/components/admin/transaction-navigation";
import { VietnamDateTimeFields } from "@/components/ui/vietnam-date-time-fields";
import { EmptyState } from "@/components/ui/empty-state";
import { queryString } from "@/lib/utils/format";
import type { TransactionField } from "@/lib/utils/transaction-query";

export type ColumnFilter = {
  id: string;
  fields?: TransactionField[];
  dates?: boolean;
  paidDate?: boolean;
};

export type TransactionColumn = { label: string; mobileHidden?: boolean; filter?: ColumnFilter };

type FilterContext = {
  path: TransactionPath;
  values: Record<string, string>;
  local: Record<string, string>;
  errors: Record<string, string>;
};

function FilterForm({ path, values, local, errors, group, label }: FilterContext & { group: ColumnFilter; label: string }) {
  const fieldNames = new Set([
    ...(group.fields?.map(field => field.name) ?? []),
    ...(group.dates ? ["fromUtc", "toUtc", "dateBy"] : []),
  ]);
  const preserved = Object.entries(values).filter(([name, value]) => value && !fieldNames.has(name));
  return <form action={path} aria-label={label} className="grid gap-3 text-sm normal-case tracking-normal">
    {preserved.map(([name, value]) => <input key={name} type="hidden" name={name} value={value} />)}
    {group.fields?.map(field => {
      const error = errors[field.name];
      const errorId = group.id + "-" + field.name + "-error";
      const accessibility = { "aria-invalid": error ? true : undefined, "aria-describedby": error ? errorId : undefined };
      return <div key={field.name}>
        <label className="admin-field">
          {field.label}
          {field.options ? <select className="input" name={field.name} defaultValue={values[field.name] ?? ""} {...accessibility}>
            <option value="">Tất cả</option>
            {field.options.map(({ value, text }) => <option key={value} value={value}>{text}</option>)}
          </select> : <input className="input" name={field.name} defaultValue={values[field.name] ?? ""}
            type={field.type === "decimal" || field.type === "integer" || field.type === "signed" ? "number" : "text"}
            step={field.type === "decimal" ? "0.01" : undefined}
            min={field.type === "decimal" || field.type === "integer" ? 0 : undefined}
            maxLength={field.maxLength} {...accessibility} />}
        </label>
        {error && <p id={errorId} className="mt-1 text-rose-300">{error}</p>}
      </div>;
    })}
    {group.dates && <>
      {group.paidDate && <label className="admin-field">Tính theo ngày
        <select className="input" name="dateBy" defaultValue={values.dateBy ?? ""}>
          <option value="">Ngày tạo đơn</option><option value="paid">Ngày thanh toán</option>
        </select>
      </label>}
      <p className="muted">Giờ Việt Nam (UTC+7)</p>
      <input type="hidden" name="previousFromUtc" value={values.fromUtc ?? ""} />
      <input type="hidden" name="previousToUtc" value={values.toUtc ?? ""} />
      <VietnamDateTimeFields name="from" label="Từ ngày" value={local.from} error={errors.fromUtc} />
      <VietnamDateTimeFields name="to" label="Đến ngày" value={local.to} error={errors.toUtc} />
    </>}
    <div className="flex flex-wrap items-center gap-2">
      <button className="button" type="submit">Áp dụng bộ lọc</button>
      {[...fieldNames].some(name => values[name] || errors[name]) && <Link className="admin-link text-sm"
        href={path + queryString(Object.fromEntries(preserved))}>{group.id === "advanced" ? "Bỏ điều kiện tra cứu" : "Bỏ lọc " + label.toLocaleLowerCase("vi")}</Link>}
    </div>
  </form>;
}

export function TransactionTable({ columns, label, children, empty, filters, advanced, info }: {
  columns: TransactionColumn[]; label: string; children: ReactNode; empty?: string;
  filters: FilterContext; advanced?: TransactionField[]; info?: ReactNode;
}) {
  const count = Object.values(filters.values).filter(Boolean).length;
  const problems = [...new Set(Object.values(filters.errors))];
  const advancedCount = advanced?.filter(field => filters.values[field.name]).length ?? 0;

  function trigger(column: TransactionColumn, mobile = false) {
    const group = column.filter;
    if (!group) return column.label;
    const active = group.fields?.some(field => filters.values[field.name]) ||
      (group.dates && Boolean(filters.values.fromUtc || filters.values.toUtc || filters.values.dateBy)) || false;
    const error = group.fields?.some(field => filters.errors[field.name]) ||
      (group.dates && Boolean(filters.errors.fromUtc || filters.errors.toUtc));
    const id = group.id + (mobile ? "-mobile" : "");
    return <TableFilterPopover id={id} label={column.label} active={active} error={error}>
      <FilterForm {...filters} group={{ ...group, id }} label={column.label} />
    </TableFilterPopover>;
  }

  return <>
    <div className="mb-3 flex flex-wrap items-start justify-between gap-2">
      {info}
      <div className="flex flex-wrap items-center gap-3">
        {count > 0 && <span className="muted text-xs">Đang dùng {count} điều kiện</span>}
        {(count > 0 || problems.length > 0) && <Link className="admin-link text-sm" href={filters.path}>Xóa bộ lọc</Link>}
      </div>
    </div>
    {advanced?.length ? <details key={queryString(filters.values)} open={advancedCount > 0 || advanced.some(field => Boolean(filters.errors[field.name]))} className="panel mb-3 rounded-lg p-3">
      <summary className="cursor-pointer text-sm font-semibold">Tra cứu theo mã{advancedCount ? ` · ${advancedCount} điều kiện` : ""}</summary>
      <div className="mt-3 max-w-lg"><FilterForm {...filters} label="Bộ lọc nâng cao" group={{ id: "advanced", fields: advanced }} /></div>
    </details> : null}
    {problems.length > 0 && <div role="alert" className="mb-3 rounded border border-rose-800 p-3 text-sm text-rose-300">
      <ul className="list-disc pl-4">{problems.map(problem => <li key={problem}>{problem}</li>)}</ul>
    </div>}
    <div className="mb-2 flex flex-wrap items-center gap-2 text-xs lg:hidden">
      {columns.filter(column => column.mobileHidden && column.filter).map(column => <div key={column.label}>{trigger(column, true)}</div>)}
    </div>
    <div className="table-wrap rounded-lg">
      <table aria-label={label} className="transaction-table">
        {empty && <caption className="caption-bottom p-3"><EmptyState title={empty} /></caption>}
        <thead><tr>{columns.map(column => <th key={column.label} scope="col" className={column.mobileHidden ? "hidden lg:table-cell" : undefined}>
          {trigger(column)}
        </th>)}</tr></thead>
        <tbody>{!empty && children}</tbody>
      </table>
    </div>
  </>;
}
