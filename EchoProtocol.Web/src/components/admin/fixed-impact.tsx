import type { UnityBalanceDefaults } from "@/lib/types/admin";
import { difficultyLabel, mapLabel } from "@/lib/utils/game-labels";

type Profile = NonNullable<UnityBalanceDefaults["profiles"]>[number];
// Names in the Unity export differ from the keys consumed by the match snapshot.
const exportedKeys: Partial<Record<string, keyof Profile>> = {
  stalkerDetectSeconds: "detectionSeconds", stalkerSearchSeconds: "searchSeconds",
  stalkerHearing: "hearingMultiplier", stalkerSpecialCooldown: "specialCooldownSeconds",
  minionCapZone1: "zone1Minions", minionCapZone2: "zone2Minions", minionCapZone3: "zone3Minions",
};

type Field = { key: string; label: string; value?: number };

export function FixedImpact({ mapId, difficulty, build, defaults, fields, enabled }: {
  mapId: string; difficulty: string; build?: string; defaults: UnityBalanceDefaults; fields: Field[]; enabled: boolean;
}) {
  const profile = defaults.available && build && defaults.gameVersion === build
    ? defaults.profiles?.find(item => item.mapId === mapId && item.difficulty === difficulty) : undefined;
  const changes: Array<Required<Field> & { before: number }> = [];
  const unknown: string[] = [];
  for (const field of fields) {
    const key = exportedKeys[field.key] ?? field.key as keyof Profile;
    const before = profile?.[key];
    if (typeof before !== "number" || !Number.isFinite(before) || field.value == null || !Number.isFinite(field.value)) {
      unknown.push(field.label);
    } else if (Math.fround(before) !== Math.fround(field.value)) {
      changes.push({ ...field, value: field.value, before });
    }
  }

  return <section aria-label="So sánh với mặc định trong game" className="rounded-lg border border-[var(--line)] p-4">
    <h3 className="font-semibold">So sánh với mặc định trong game</h3>
    <p className="mt-1 text-sm">{mapLabel(mapId)} · {difficultyLabel(difficulty)} · {build || "Chưa xác định bản game"}</p>
    <p className="muted my-2 text-sm">{enabled
      ? "Sau khi kích hoạt, chỉ trận mới dùng cấu hình cố định tương thích mới nhận các thay đổi. Trận đã khóa cấu hình giữ nguyên."
      : "Nguồn Web đang tắt. Trận mới dùng mặc định trong game."} Thông số nâng cao để trống dùng giá trị trong game.</p>
    {!profile ? <p className="text-sm">Chưa có bộ mặc định khớp bản game, bản đồ và độ khó để so sánh.</p> : <>
      {changes.length > 0 ? <dl className="divide-y divide-white/10 text-sm">
        {changes.map(row => <div key={row.key} className="flex flex-wrap justify-between gap-2 py-2">
          <dt>{row.label}</dt><dd className="tabular-nums"><span className="sr-only">Mặc định </span>{Number(row.before.toPrecision(7))} → <span className="sr-only">Cấu hình </span>{Number(row.value.toPrecision(7))}</dd>
        </div>)}
      </dl> : <p className="text-sm">Không có khác biệt trong các thông số đối chiếu được.</p>}
      {unknown.length > 0 && <details className="muted mt-2 text-sm">
        <summary className="cursor-pointer">{unknown.length} thông số chưa đủ dữ liệu để so sánh</summary>
        <p className="mt-2">{unknown.join(" · ")}</p>
      </details>}
    </>}
  </section>;
}
