import type { ReactNode } from "react";

const centeredColumns = new Set(["Trạng thái", "Trạng thái phòng", "Trạng thái trận", "Kết quả", "Cấp", "Cấp mua"]);
const columnAlignment = (label: string) => centeredColumns.has(label) ? "md:text-center" : undefined;

export function RecordTable({ label, headings, headingControls, children }: {
  label: string;
  headings: string[];
  headingControls?: Record<string, ReactNode>;
  children: ReactNode;
}) {
  return <div className="table-wrap rounded-lg">
    <table className="portal-record-table" role="table" aria-label={label}>
      <thead role="rowgroup"><tr role="row">
        {headings.map(heading => <th key={heading} role="columnheader" scope="col" className={columnAlignment(heading)}>{headingControls?.[heading] ? <>
          <span className="md:hidden">{heading}</span>
          <div className="hidden md:block">{headingControls[heading]}</div>
        </> : heading}</th>)}
      </tr></thead>
      <tbody role="rowgroup">{children}</tbody>
    </table>
  </div>;
}

export function RecordCell({ label, children }: { label: string; children: ReactNode }) {
  return <td role="cell" className={columnAlignment(label)}>
    <span className="portal-record-label" aria-hidden="true">{label}</span>
    <div className="portal-record-value">{children}</div>
  </td>;
}
