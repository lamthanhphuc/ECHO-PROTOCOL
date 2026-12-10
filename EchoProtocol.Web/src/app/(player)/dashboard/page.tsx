import Link from "next/link";
import { PlayerLevelProgress } from "@/components/player/player-level-progress";
import { PageHeader, Panel } from "@/components/ui/panel";
import { playerApi } from "@/lib/api/server-api";
import { mapLabel } from "@/lib/utils/game-labels";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";

export const metadata = { title: "Tổng quan" };

export default async function DashboardPage() {
  const profile = await playerApi.profile();
  const recent = profile.recentMatch;
  return <>
    <PageHeader title="Tổng quan" />
    <p className="mb-4 rounded-lg border border-[var(--line)] p-3 text-sm">
      Hãy cập nhật ECHO PROTOCOL Windows từ kênh phát hành chính thức trước khi bắt đầu trận có thưởng.
      Nếu trò chơi yêu cầu cập nhật, hãy đóng bản cũ và mở bản mới trước khi tạo lại trận.
    </p>
    <div className="grid max-w-4xl gap-4 sm:grid-cols-2">
      <Panel className="flex min-w-0 flex-col items-start gap-3">
        <h2 className="text-xl font-semibold">Cấp {profile.level}</h2>
        <div className="w-full"><PlayerLevelProgress profile={profile} /></div>
        <Link className="button button-secondary mt-auto" href="/profile">Xem hồ sơ</Link>
      </Panel>
      <Panel className="flex min-w-0 flex-col items-start gap-3">
        <h2 className="text-sm font-semibold">Số dư</h2>
        <p className="text-2xl font-semibold tabular-nums">{formatNumber(profile.walletBalance)} xu</p>
        <Link className="button button-secondary mt-auto" href="/wallet">Mở ví</Link>
      </Panel>
      <Panel className="sm:col-span-2">
        <h2 className="font-semibold">Thành tích</h2>
        <p className="mt-2">{formatNumber(profile.totalMatches)} trận đã chơi · {formatNumber(profile.totalWins)} trận thắng</p>
        {recent ? <p className="muted mt-2 text-sm">Trận gần nhất · {mapLabel(recent.mapId)} · {recent.outcome === "WIN" ? "Thắng" : recent.outcome === "LOSE" ? "Thua" : "Chưa rõ kết quả"} · {formatAdminDate(recent.endedAtUtc)}</p>
          : profile.totalMatches === 0 && <p className="muted mt-2 text-sm">Chưa có trận nào được ghi nhận.</p>}
      </Panel>
    </div>
  </>;
}
