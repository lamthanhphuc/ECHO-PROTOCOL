import Link from "next/link";
import { PageHeader, Panel } from "@/components/ui/panel";
import { DashboardRefresh } from "./dashboard-refresh";

export const eventPromotionPages = [
  { href: "/admin/event-gifts", label: "Quà sự kiện" },
  { href: "/admin/shop-promotions", label: "Ưu đãi giờ vàng" },
] as const;

export function EventPromotionHeader({ active }: { active: typeof eventPromotionPages[number]["href"] }) {
  return <>
    <PageHeader title="Sự kiện và ưu đãi" />
    <nav aria-label="Sự kiện và ưu đãi" className="mb-4 flex flex-wrap gap-1 rounded-lg border border-[var(--line)] p-1">
      {eventPromotionPages.map(({ href, label }) => <Link key={href} href={href} className="portal-nav-link"
        aria-current={href === active ? "page" : undefined}>{label}</Link>)}
    </nav>
  </>;
}

export function EventPromotionUnavailable({ name }: { name: string }) {
  return <Panel>
    <p role="status" className="mb-3">Chưa tải được {name}. Làm mới để thử lại.</p>
    <DashboardRefresh label="Làm mới" />
  </Panel>;
}
