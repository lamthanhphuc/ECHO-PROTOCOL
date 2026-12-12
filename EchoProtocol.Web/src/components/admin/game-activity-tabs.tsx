import Link from "next/link";

const tabs = [
  { key: "players", href: "/admin/activity", label: "Người chơi" },
  { key: "matches", href: "/admin/activity/matches", label: "Bản đồ và trận đấu" },
  { key: "quality", href: "/admin/activity/quality", label: "Chất lượng chơi" },
] as const;

export function GameActivityTabs({ active, days }: { active: typeof tabs[number]["key"]; days: number }) {
  return <nav className="operation-tabs" aria-label="Báo cáo hoạt động game">
    {tabs.map(tab => <Link className="portal-nav-link justify-center" key={tab.key} href={tab.href + "?days=" + days}
      aria-current={tab.key === active ? "page" : undefined}>{tab.label}</Link>)}
  </nav>;
}
