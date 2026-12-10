import type { ReactNode } from "react";
import { requireSession } from "@/lib/auth/session";
import { PortalShell } from "@/components/layout/portal-shell";
import { requireCurrentAgreement } from "@/lib/auth/agreements";

const items = [
  { href: "/dashboard", label: "Tổng quan", group: "Tài khoản" },
  { href: "/profile", label: "Hồ sơ", group: "Tài khoản" },
  { href: "/shop", label: "Cửa hàng", group: "Vật phẩm" },
  { href: "/inventory", label: "Kho đồ", group: "Vật phẩm" },
  { href: "/wallet", label: "Ví", group: "Giao dịch" },
];

export default async function PlayerLayout({ children }: { children: ReactNode }) {
  const session = await requireSession("PLAYER");
  await requireCurrentAgreement();
  return <PortalShell session={session} items={items} mode="PLAYER">{children}</PortalShell>;
}
