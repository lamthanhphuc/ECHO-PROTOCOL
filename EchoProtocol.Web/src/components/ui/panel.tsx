import Link from "next/link";
import type { ReactNode } from "react";

export function Panel({ children, className = "" }: { children: ReactNode; className?: string }) {
  return <section className={`panel rounded-lg p-4 sm:p-5 ${className}`}>{children}</section>;
}

export function PageHeader({ eyebrow, title, description }: {
  eyebrow?: string; title: string; description?: string;
}) {
  return <header className="mb-4 min-w-0 max-w-full [overflow-wrap:anywhere] sm:mb-6">
    {eyebrow && <p className="eyebrow mb-2">{eyebrow}</p>}
    <h1 className="page-title text-3xl font-semibold tracking-wide text-white md:text-4xl">{title}</h1>
    {description && <p className="muted mt-2 max-w-3xl text-sm">{description}</p>}
  </header>;
}

export function StatCard({ label, value, detail, href }: { label: string; value: ReactNode; detail?: string; href?: string }) {
  const content = <>
    <p className="eyebrow">{label}</p>
    <p className="page-title mt-2 break-words text-3xl font-semibold text-white">{value}</p>
    {detail && <p className="muted mt-2 text-xs">{detail}</p>}
  </>;
  return href ? <Link href={href}
    className="panel group block rounded-lg p-4 hover:border-[#cf7774] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#ffb5ab] sm:p-5">
    <div className="flex items-start justify-between gap-2">
      <div className="min-w-0 group-hover:[&>.eyebrow]:underline">{content}</div>
      <span aria-hidden="true" className="admin-link shrink-0 text-sm">↗</span>
    </div>
  </Link> : <Panel>{content}</Panel>;
}
