import { PlayerRefresh } from "@/components/player/player-refresh";
import Link from "next/link";
import { PlayerLevelProgress } from "@/components/player/player-level-progress";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge } from "@/components/ui/status-badge";
import { playerApi } from "@/lib/api/server-api";
import { matchMapLabel } from "@/lib/utils/game-labels";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";

export const metadata = { title: "Tổng quan" };

export default async function DashboardPage() {
  const profile = await playerApi.profile();
  const recent = profile.recentMatch;
  const winRate = profile.totalMatches > 0
    ? new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 }).format(profile.totalWins / profile.totalMatches)
    : "—";
  return <>
    <div className="flex flex-wrap items-start justify-between gap-x-3">
      <PageHeader title="Tổng quan" />
      <PlayerRefresh />
    </div>
    <div className="grid gap-4 sm:grid-cols-2">
      <Panel className="flex min-w-0 flex-col items-start gap-3">
        <h2 className="text-xl font-semibold">Cấp {profile.level}</h2>
        <div className="w-full"><PlayerLevelProgress profile={profile} /></div>
        <Link className="button button-secondary mt-auto" href="/profile">Xem hồ sơ</Link>
      </Panel>
      <Panel className="flex min-w-0 flex-col items-start gap-3">
        <h2 className="text-sm font-semibold">Số dư</h2>
        <p className="text-2xl font-semibold tabular-nums">{formatNumber(profile.walletBalance)} Credits</p>
        <Link className="button button-secondary mt-auto" href="/wallet">Mở ví</Link>
      </Panel>
      <Panel>
        <h2 className="text-xl font-semibold">Thành tích</h2>
        <dl className="mt-4 grid grid-cols-3 gap-2">
          {[
            ["Trận đã chơi", formatNumber(profile.totalMatches)],
            ["Trận thắng", formatNumber(profile.totalWins)],
            ["Tỷ lệ thắng", winRate],
          ].map(([label, value]) => <div key={label} className="rounded-md border border-[var(--line)] p-2 lg:p-3">
            <dt className="muted text-sm">{label}</dt>
            <dd className="mt-1 text-lg font-semibold tabular-nums lg:text-2xl">{value}</dd>
          </div>)}
        </dl>
      </Panel>
      <Panel>
        <h2 className="text-xl font-semibold">Trận gần nhất</h2>
        {recent ? <div className="mt-4 flex flex-wrap items-start justify-between gap-3">
          <div>
            <p className="font-semibold">{recent.mapId ? matchMapLabel(recent.mapId) : "Bản đồ chưa xác định"}</p>
            <time className="muted mt-1 block text-sm" dateTime={recent.endedAtUtc}>{formatAdminDate(recent.endedAtUtc)}</time>
          </div>
          <StatusBadge status={recent.outcome}
            label={recent.outcome === "WIN" || recent.outcome === "LOSE" ? undefined : "Chưa rõ kết quả"} />
        </div> : <p className="muted mt-4 text-sm">
          {profile.totalMatches === 0 ? "Chưa có trận nào được ghi nhận." : "Chưa có thông tin trận gần nhất."}
        </p>}
      </Panel>
    </div>
  </>;
}
