"use client";

import Link from "next/link";
import Image from "next/image";
import { usePathname } from "next/navigation";
import { statusLabel } from "@/components/ui/status-badge";
import type { ReactNode } from "react";
import type { SessionUser } from "@/lib/types/auth";
import { LogoutButton } from "@/components/auth/logout-button";

interface NavItem { href: string; label: string; group?: string; }

export function PortalShell({ session, items, children, mode }: {
  session: SessionUser; items: NavItem[]; children: ReactNode; mode: "PLAYER" | "ADMIN";
}) {
  const pathname = usePathname();
  const activeHref = items.filter((item) => pathname === item.href || pathname.startsWith(`${item.href}/`)).at(-1)?.href;
  const admin = mode === "ADMIN";
  const navLabel = admin ? "Điều hướng quản trị" : "Điều hướng người chơi";
  const currentItem = items.find((item) => item.href === activeHref);
  return <div className="admin-shell min-h-screen lg:grid lg:grid-cols-[252px_minmax(0,1fr)]">
    <aside className="panel sticky top-0 hidden h-dvh min-h-0 flex-col rounded-none border-y-0 border-l-0 p-4 lg:flex">
      <Brand />
      <nav className="mt-5 flex min-h-0 flex-1 flex-col gap-0.5 overflow-y-auto [scrollbar-width:thin] [scrollbar-color:var(--line)_transparent]" aria-label={navLabel}>
        {items.map((item, index) => <div key={item.href}>
          {item.group && item.group !== items[index - 1]?.group && <p className="muted pb-1 pt-3 text-xs font-semibold uppercase tracking-wider">{item.group}</p>}
          <Link href={item.href}
          aria-current={activeHref === item.href ? "page" : undefined}
          className="portal-nav-link block">
          {item.label}
        </Link></div>)}
      </nav>
      <div className="mt-3 shrink-0 border-t border-[var(--line)] pt-3"><LogoutButton /></div>
    </aside>
    <div className="min-w-0">
      <header className={`admin-topbar flex min-h-16 items-center justify-between gap-4 border-b border-[var(--line)] px-4 md:px-7 ${admin ? "" : "lg:hidden"}`}>
        <div className="lg:hidden"><Brand /></div>
        {admin && <div className="hidden min-w-0 lg:block"><p className="truncate text-sm font-semibold text-white">{currentItem?.label ?? "Tổng quan"}</p></div>}
        {admin && <div className="ml-auto text-right">
          <p className="text-sm text-white">{session.username}</p>
          <p className="text-xs text-[var(--muted)]">{statusLabel(session.role)}</p>
        </div>}
      </header>
      <details className="admin-mobile-nav border-b border-[var(--line)] lg:hidden">
        <summary className="cursor-pointer px-4 py-3 text-sm font-semibold text-white">{admin ? `Menu quản trị · ${currentItem?.label ?? "Tổng quan"}` : "Menu người chơi"}</summary>
        <nav className="grid max-h-[60vh] gap-1 overflow-y-auto px-3 pb-4" aria-label={`${navLabel} di động`}>
          {items.map((item, index) => <div key={item.href}>
            {item.group && item.group !== items[index - 1]?.group && <p className="muted pb-1 pt-3 text-xs font-semibold uppercase tracking-wider">{item.group}</p>}
            <Link href={item.href} onClick={(event) => { const menu = event.currentTarget.closest("details"); if (menu) menu.open = false; }}
              aria-current={activeHref === item.href ? "page" : undefined} className="portal-nav-link block">{item.label}</Link>
          </div>)}
          <div className="mt-3 border-t border-[var(--line)] pt-3"><LogoutButton /></div>
        </nav>
      </details>
      <main className="mx-auto w-full max-w-[1500px] p-4 pt-6 md:p-7 md:pt-8">{children}</main>
    </div>
  </div>;
}

function Brand() {
    return (
      <div className="flex justify-center">
        <Image src="/echo-title.png?v=2" alt="ECHO PROTOCOL" width={2048} height={754} className="block h-auto w-full max-w-[200px]" />
      </div>
    );
}
