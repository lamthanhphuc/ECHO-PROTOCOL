"use client";

import Link from "next/link";
import Image from "next/image";
import { usePathname, useSearchParams } from "next/navigation";
import { financePeriods } from "@/components/admin/finance-copy";
import { statusLabel } from "@/components/ui/status-badge";
import { useEffect, useRef, type ReactNode } from "react";
import type { SessionUser } from "@/lib/types/auth";
import { LogoutButton } from "@/components/auth/logout-button";

interface NavItem { href: string; label: string; group?: string; aliases?: string[]; }

export function PortalShell({ session, items, children, mode }: {
  session: SessionUser; items: NavItem[]; children: ReactNode; mode: "PLAYER" | "ADMIN";
}) {
  const pathname = usePathname();
  const search = useSearchParams();
  const main = useRef<HTMLElement>(null);
  const mobileMenu = useRef<HTMLDetailsElement>(null);
  const focusAfterNavigation = useRef(false);
  useEffect(() => {
    if (!focusAfterNavigation.current) return;
    focusAfterNavigation.current = false;
    main.current?.focus({ preventScroll: true });
  }, [pathname]);
  const admin = mode === "ADMIN";
  const activeHref = items.filter(item => [item.href, ...(item.aliases ?? [])]
    .some(href => pathname === href || (href !== "/admin" && pathname.startsWith(href + "/"))))
    .sort((first, second) => second.href.length - first.href.length)[0]?.href;
  const navLabel = admin ? "Điều hướng quản trị" : "Điều hướng người chơi";
  const currentItem = items.find((item) => item.href === activeHref);
  const groups = new Map<string, NavItem[]>();
  for (const item of items) {
    const group = item.group ?? navLabel;
    groups.set(group, [...(groups.get(group) ?? []), item]);
  }
  function navigate(href: string) {
    if (mobileMenu.current) mobileMenu.current.open = false;
    if (pathname === href) main.current?.focus({ preventScroll: true });
    else focusAfterNavigation.current = true;
  }

  const period = financePeriods.find(days => String(days) === search.get("days"));
  function navHref(href: string) {
    return admin && period && ["/admin", "/admin/activity", "/admin/finance"].includes(href)
      ? href + "?days=" + period : href;
  }

  const mobileLink = (item: NavItem) => <Link key={item.href} href={navHref(item.href)} onNavigate={() => navigate(item.href)}
    aria-current={activeHref === item.href ? "page" : undefined} className="portal-nav-link flex min-h-11 items-center break-words text-sm">{item.label}</Link>;
  return <div className={`admin-shell min-h-screen lg:grid lg:grid-cols-[252px_minmax(0,1fr)] ${admin ? "admin-operations-theme" : ""}`}>
    <a className="portal-skip" href="#portal-main">Đến nội dung chính</a>
    <aside className="panel sticky top-0 hidden h-dvh min-h-0 flex-col rounded-none border-y-0 border-l-0 p-4 lg:flex">
      <Brand />
      <nav className={`mt-4 flex min-h-0 flex-1 flex-col gap-0.5 overflow-y-auto [scrollbar-width:thin] [scrollbar-color:var(--line)_transparent] ${admin ? "admin-desktop-nav" : ""}`} aria-label={navLabel}>
        {items.map((item, index) => <div key={item.href}>
          {item.group && item.group !== items[index - 1]?.group && <p className="muted pb-1 pt-2 text-xs font-semibold uppercase tracking-wider">{item.group}</p>}
          <Link href={navHref(item.href)} onNavigate={() => navigate(item.href)}
          aria-current={activeHref === item.href ? "page" : undefined}
          className="portal-nav-link block">
          {item.label}
        </Link></div>)}
      </nav>
      <div className="mt-3 shrink-0 border-t border-[var(--line)] pt-3"><LogoutButton /></div>
    </aside>
    <div className="min-w-0">
      <header className={`admin-topbar flex min-h-16 items-center justify-between gap-4 border-b border-[var(--line)] px-4 md:px-7 ${admin ? "" : "lg:hidden"}`}>
        <div className="lg:hidden"><Brand compact /></div>
        {admin && <div className="hidden min-w-0 lg:block"><p className="truncate text-sm font-semibold text-white">{currentItem?.group ?? "Quản trị"}</p></div>}
        {admin && <div className="ml-auto min-w-0 text-right">
          <p className="break-words text-sm text-white">{session.username}</p>
          <p className="text-xs text-[var(--muted)]">{statusLabel(session.role)}</p>
        </div>}
      </header>
      <details ref={mobileMenu} className="admin-mobile-nav border-b border-[var(--line)] lg:hidden" onKeyDown={event => {
        if (event.key !== "Escape" || !event.currentTarget.open) return;
        event.preventDefault();
        event.currentTarget.open = false;
        event.currentTarget.querySelector("summary")?.focus();
        event.stopPropagation();
      }}>
        <summary className="min-h-11 cursor-pointer break-words px-4 py-3 text-sm font-semibold text-white">
          {admin ? "Menu quản trị" : "Menu người chơi"}{currentItem && <span className="muted"> · {currentItem.label}</span>}
        </summary>
        <nav className={`grid max-h-[65dvh] gap-2 overflow-y-auto overscroll-contain px-3 pb-4 ${admin ? "grid-cols-2" : ""}`}
          aria-label={navLabel + " di động"}>
          {[...groups].map(([group, links]) => <div key={group}
            className={admin ? "min-w-0 rounded-md border border-[var(--line)] p-1" : undefined}>
            <p className="muted px-2 pb-1 pt-2 text-xs font-semibold">{group}</p>
            {links.map(mobileLink)}
          </div>)}
          <div className="col-span-full mt-1 border-t border-[var(--line)] pt-3"><LogoutButton /></div>
        </nav>
      </details>
      <main id="portal-main" ref={main} tabIndex={-1} className="mx-auto w-full max-w-[1500px] p-4 pt-4 md:p-7 md:pt-7">{children}</main>
    </div>
  </div>;
}

function Brand({ compact = false }: { compact?: boolean } = {}) {
    return (
      <div className="flex justify-center">
        <Image src="/echo-title.png?v=2" alt="ECHO PROTOCOL" loading="eager" width={2048} height={754} className={"block h-auto w-full " + (compact ? "max-w-[112px]" : "max-w-[200px]")} />
      </div>
    );
}
