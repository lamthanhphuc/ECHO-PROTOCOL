import Link from "next/link";

const links = [
  { href: "/wallet", label: "Nạp Credits" },
  { href: "/wallet/history", label: "Lịch sử nạp" },
  { href: "/wallet/history/purchases", label: "Lịch sử mua" },
  { href: "/wallet/ledger", label: "Biến động số dư" },
] as const;

export function WalletNavigation({ path }: { path: typeof links[number]["href"] }) {
  return <nav aria-label="Mục trong Ví" className="mb-4 grid max-w-4xl grid-cols-2 gap-1 rounded-lg border border-[var(--line)] p-1 md:grid-cols-4">
    {links.map(({ href, label }) => <Link key={href} href={href} aria-current={href === path ? "page" : undefined}
      className="portal-nav-link flex min-h-11 items-center">{label}</Link>)}
  </nav>;
}
