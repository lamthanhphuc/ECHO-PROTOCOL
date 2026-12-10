"use client";

import { useRef } from "react";

export function TableFilterPopover({ id, label, active, error, triggerLabel = label, wide = false, children }: {
  id: string; label: string; active: boolean; error?: boolean; triggerLabel?: string; wide?: boolean; children: React.ReactNode;
}) {
  const popover = useRef<HTMLDivElement>(null);
  return <>
    <button type="button" popoverTarget={id} aria-label={triggerLabel === label ? `Lọc ${label}` : `${triggerLabel} ${label.toLocaleLowerCase("vi")}`} aria-haspopup="dialog"
      className={`admin-table-filter-trigger${active ? " is-active" : ""}${error ? " border-rose-400" : ""}`}
      onClick={(event) => {
        const rect = event.currentTarget.getBoundingClientRect();
        const menu = popover.current;
        if (!menu) return;
        requestAnimationFrame(() => {
          if (!menu.matches(":popover-open")) return;
          const width = menu.offsetWidth;
          const availableBelow = window.innerHeight - rect.bottom - 14;
          menu.style.left = `${Math.max(8, Math.min(rect.left, window.innerWidth - width - 8))}px`;
          if (wide && window.innerWidth >= 1024) {
            const availableAbove = rect.top - 14;
            const openBelow = availableBelow >= 360 || availableBelow >= availableAbove;
            menu.style.setProperty("--match-filter-space", `${openBelow ? availableBelow : availableAbove}px`);
            menu.style.top = openBelow ? `${rect.bottom + 6}px` : "auto";
            menu.style.bottom = openBelow ? "auto" : `${window.innerHeight - rect.top + 6}px`;
          } else {
            const height = menu.offsetHeight;
            const top = height <= availableBelow ? rect.bottom + 6
              : rect.top - height - 6 >= 8 ? rect.top - height - 6
              : window.innerHeight - height - 8;
            menu.style.top = `${Math.max(8, top)}px`;
            menu.style.bottom = "auto";
          }
          if (!menu.contains(document.activeElement)) {
            menu.querySelector<HTMLElement>("input:not([type=hidden]), select, button")?.focus({ preventScroll: true });
          }
        });
      }}>
      {triggerLabel} <span aria-hidden="true" className="whitespace-nowrap">▾</span>
    </button>
    <div id={id} ref={popover} popover="auto" role="dialog" aria-labelledby={id + "-title"} className={`admin-table-filter-popover${wide ? " match-filter-popover" : ""}`}>
      <h2 id={id + "-title"} className="mb-3 text-sm font-semibold normal-case tracking-normal">Lọc {label}</h2>
      {children}
    </div>
  </>;
}
