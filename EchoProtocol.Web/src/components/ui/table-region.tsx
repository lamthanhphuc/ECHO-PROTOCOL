"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";

export function TableRegion({ label, children, className = "", compactHeight = false }: {
  label: string;
  children: ReactNode;
  className?: string;
  compactHeight?: boolean;
}) {
  const region = useRef<HTMLDivElement>(null);
  const help = useId();
  const [overflowing, setOverflowing] = useState(false);

  useEffect(() => {
    const wrapper = region.current;
    const table = wrapper?.firstElementChild;
    if (!wrapper || !table) return;
    const measure = () => setOverflowing(wrapper.clientWidth > 0 &&
      (wrapper.scrollWidth > wrapper.clientWidth + 1 || wrapper.scrollHeight > wrapper.clientHeight + 1));
    const observer = new ResizeObserver(measure);
    observer.observe(wrapper);
    observer.observe(table);
    measure();
    return () => observer.disconnect();
  }, []);

  return <div className={`min-w-0 ${className}`}>
    {overflowing && <p className="muted mb-2 text-xs" id={help}>{compactHeight ? "Cuộn để xem thêm dữ liệu." : "Cuộn ngang để xem thêm."}<span className="sr-only"> Dùng phím mũi tên khi đang chọn bảng.</span></p>}
    <div ref={region} role={overflowing ? "region" : undefined} aria-label={overflowing ? label : undefined}
      aria-describedby={overflowing ? help : undefined} tabIndex={overflowing ? 0 : undefined} className={`table-wrap portal-table-scroll rounded-lg ${compactHeight ? "max-h-72 overflow-auto" : ""}`}>
      {children}
    </div>
  </div>;
}
