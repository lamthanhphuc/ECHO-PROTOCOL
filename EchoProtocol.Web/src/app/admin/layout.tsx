import type { ReactNode } from "react";
import { transactionPages } from "@/components/admin/transaction-navigation";
import { eventPromotionPages } from "@/components/admin/event-promotion-navigation";
import { PortalShell } from "@/components/layout/portal-shell";
import { requireSession } from "@/lib/auth/session";

const items = [
  { href: "/admin", label: "Tổng quan", group: "Vận hành" },
  { href: "/admin/activity", label: "Hoạt động game", group: "Vận hành" },
  { href: "/admin/matches", aliases: ["/admin/rooms"], label: "Phòng và trận đấu", group: "Vận hành" },
  { href: "/admin/users", label: "Người dùng", group: "Vận hành" },
  { href: "/admin/remote-fixed", label: "Cấu hình trận", group: "Cấu hình trò chơi" },
  { href: "/admin/chat-words", label: "Từ cấm chat", group: "Cấu hình trò chơi" },
  { href: "/admin/announcements", label: "Thông báo", group: "Cấu hình trò chơi" },
  { href: "/admin/adaptive", label: "Điều chỉnh độ khó", group: "AI và báo cáo" },
  { href: "/admin/ai-profile", label: "Cách tính hồ sơ AI", group: "AI và báo cáo" },
  { href: "/admin/balance-analytics", label: "Báo cáo trận đấu", group: "AI và báo cáo" },
  { href: "/admin/finance", label: "Nạp và chi", group: "Cửa hàng và giao dịch" },
  { href: "/admin/payment-packages", label: "Quản lý gói nạp", group: "Cửa hàng và giao dịch" },
  { href: "/admin/economy", label: "Giá và phần thưởng", group: "Cửa hàng và giao dịch" },
  { href: eventPromotionPages[0].href, aliases: [eventPromotionPages[1].href], label: "Sự kiện và ưu đãi", group: "Cửa hàng và giao dịch" },
  { href: transactionPages[0].href, aliases: transactionPages.slice(1).map(page => page.href), label: "Giao dịch", group: "Cửa hàng và giao dịch" },
];

export default async function AdminLayout({ children }: { children: ReactNode }) {
  const session = await requireSession("ADMIN");
  return <PortalShell session={session} items={items} mode="ADMIN">{children}</PortalShell>;
}
