import Link from "next/link";
import { PageHeader } from "@/components/ui/panel";

export const transactionPages = [
  { href: "/admin/payments", label: "Thanh toán" },
  { href: "/admin/wallet-transactions", label: "Cộng và trừ Credits" },
  { href: "/admin/purchases", label: "Mua vật phẩm" },
] as const;

export type TransactionPath = typeof transactionPages[number]["href"];

export function TransactionTabs({ active }: { active: TransactionPath }) {
  return <nav aria-label="Đối soát giao dịch" className="mb-4 flex flex-wrap gap-1 rounded-lg border border-[var(--line)] p-1">
    {transactionPages.map(({ href, label }) => <Link key={href} href={href}
      className="portal-nav-link" aria-current={href === active ? "page" : undefined}>{label}</Link>)}
  </nav>;
}

export function TransactionHeader({ active }: { active: TransactionPath }) {
  return <><PageHeader title="Giao dịch" /><TransactionTabs active={active} /></>;
}
