import { StatusBadge } from "@/components/ui/status-badge";
import { adaptiveDecisionStage, adaptiveEvidenceValue, adaptiveParameterLabels, adaptiveReasons } from "@/lib/types/adaptive";
import type { AdaptiveMatchAudit } from "@/lib/types/adaptive";
import { formatAdminDate as formatDate, formatNumber } from "@/lib/utils/format";
import { reasonLabel } from "@/lib/utils/profile-job-reason";
import { ProfileReprocessButton } from "./profile-reprocess-button";

const objectiveNotes: Record<string, string> = {
  PHASE_REGISTRY_NOT_CONFIGURED: "Hồ sơ được lập khi chưa cấu hình giai đoạn mục tiêu.",
  OBJECTIVE_PHASE_PAIR_MISSING: "Thiếu mốc bắt đầu hoặc kết thúc của ít nhất một giai đoạn mục tiêu.",
  OBJECTIVE_PHASES_UNSUPPORTED: "Bản đồ này chưa hỗ trợ tính thời gian mục tiêu.",
  OBJECTIVE_MAP_MISMATCH: "Không xác nhận được bản đồ từ dữ liệu trận.",
  OBJECTIVE_PHASE_SEQUENCE_INVALID: "Các mốc giai đoạn bị trùng hoặc sai thứ tự.",
  OBJECTIVE_PHASE_DURATION_NEGATIVE: "Thời điểm kết thúc sớm hơn thời điểm bắt đầu.",
  OBJECTIVE_PHASE_OVERLAP_FORBIDDEN: "Các giai đoạn mục tiêu bị chồng thời gian.",
  STREAM_INCOMPLETE: "Dữ liệu sự kiện trận chưa đầy đủ.",
};

function hasVerifiedApplyReceipt(item: AdaptiveMatchAudit["decisions"][number]) {
  const receipt = item.applyReceipt;
  const validId = (id: string | undefined) => !!id && id !== "00000000-0000-0000-0000-000000000000";
  return item.approvalStatus === "APPROVED" && item.applyStatus === "APPLIED"
    && item.hostAppliedRevision === item.planRevision && !!receipt
    && validId(receipt.receiptId) && validId(receipt.effectEventId)
    && Number.isInteger(receipt.appliedTick) && receipt.appliedTick >= 0
    && !!receipt.appliedAtUtc;
}

function decisionLabel(item: AdaptiveMatchAudit["decisions"][number], verifiedReceipt: boolean, hostEvidenceUnavailable = false) {
  if (item.approvalStatus === "HOLD") return "Giữ nguyên độ khó";
  if (item.applyStatus === "FAILED_EFFECT") return "Chủ phòng đã xác nhận · Áp dụng thất bại";
  if (item.applyStatus === "ABORTED") return "Đã hủy điều chỉnh";
  if (item.applyStatus === "APPLIED") return verifiedReceipt
    ? item.behaviorallyVerified ? "Đã xác minh hiệu ứng trong trận" : "Đã áp dụng · Chưa xác minh hiệu ứng"
    : "Chưa xác minh được việc áp dụng";
  if (item.applyStatus === "PENDING") return item.hostAppliedRevision === item.planRevision
    ? "Chủ phòng đã xác nhận · Chờ áp dụng"
    : hostEvidenceUnavailable ? "Đã duyệt · Tạm thời chưa đọc được xác nhận" : "Đã duyệt · Chờ chủ phòng xác nhận";
  return "Chưa có bằng chứng áp dụng";
}

export function AdaptiveMatchPanel({ audit, matchId }: { audit: AdaptiveMatchAudit; matchId: string }) {
  const { baseline, preMatch, decisions, profile, teamProfile, evidence } = audit;
  const preview = teamProfile?.objectivePreview;
  const objectiveNote = teamProfile && objectiveNotes[preview?.reason ?? teamProfile.processingReason];
  const registry = preview?.version ?? teamProfile?.phaseRegistryVersion;
  const teamIssue = teamProfile?.status === "Invalid" || teamProfile?.status === "Ineligible";
  const teamMetrics = teamProfile ? ([
    ["Thời gian mục tiêu (giây)", preview?.seconds ?? teamProfile.objectiveTimeSeconds, preview?.status ?? teamProfile.objectiveTimeStatus],
    ["Điểm sinh tồn", teamProfile.survivalScore, teamProfile.survivalStatus],
    ["Điểm phối hợp", teamProfile.teamworkScore, teamProfile.teamworkStatus],
    ["Điểm sử dụng tài nguyên", teamProfile.resourceEfficiencyScore, teamProfile.resourceStatus],
    ["Điểm hiệu quả đội", teamProfile.teamPerformanceScore, teamProfile.performanceStatus],
  ] as const) : [];
  const purpose = baseline?.matchPurpose === "PRODUCTION" ? "Trận thường"
    : baseline?.matchPurpose === "PRACTICE" ? "Trận luyện tập"
      : baseline?.matchPurpose === "QA" ? "Trận thử nghiệm" : null;
  return <details className="panel mt-5 p-5">
    <summary className="cursor-pointer text-lg font-semibold">Cấu hình và điều chỉnh độ khó</summary>
    <div className="mt-5 space-y-5">
    {baseline && <section>
      <h3 className="mb-2 font-semibold">Cấu hình lúc bắt đầu trận</h3>
      <p className="text-sm">{baseline.source === "LOCAL" ? "Mặc định trong game" : baseline.source === "REMOTE_FIXED" ? "Cấu hình từ Web" : "Chưa xác định nguồn cấu hình"}
        {purpose && " · " + purpose}</p>
      {baseline.buildVersion && <p className="text-sm">Bản game · {baseline.buildVersion}</p>}
      <details className="muted mt-1 text-xs">
        <summary className="cursor-pointer">Chi tiết kỹ thuật</summary>
        <code className="break-all">{[baseline.source, baseline.version, baseline.matchDataPolicy, baseline.hash].filter(Boolean).join(" · ")}</code>
      </details>
    </section>}
    {!baseline && <p className="muted text-sm">Chưa có dữ liệu cấu hình nền cho trận này.</p>}
    <section>
      <h3 className="mb-2 font-semibold">Quyết định trước trận</h3>
      {preMatch.length === 0 && <p className="muted text-sm">Chưa có quyết định trước trận.</p>}
      {preMatch.map((item) => <div key={item.decisionId} className="mb-2 space-y-1 break-words rounded border border-[var(--line)] p-3 text-sm">
        <p><strong>{item.usedFixedFallback ? "Dùng cấu hình dự phòng" : item.resolutionResult === "ADAPTIVE_CONFIG_ISSUED" ? "Đã chọn cấu hình do AI đề xuất" : "Đã ghi quyết định"}</strong> · {item.isCurrent ? "Quyết định hiện hành" : "Đã được thay thế"} · {formatDate(item.committedAtUtc)}</p>
        <p>Quy mô đội · {item.teamSize} người</p>
        {item.preMatchRule === "AED-PRE-010-SURVIVAL-LOW-RELIEVE" && <p>AI chọn giảm áp lực vì điểm sinh tồn thấp.</p>}
        {item.preMatchRule === "AED-PRE-030-BOTH-HIGH-INCREASE" && <p>AI chọn tăng áp lực dựa trên hồ sơ đội.</p>}
        {item.usedFixedFallback && <p>Lý do dùng cấu hình dự phòng · {adaptiveReasons[item.fallbackReasonCode ?? ""] ?? "Chưa có diễn giải"}
        </p>}
        <p>{item.appliedAtUtc ? `Chủ phòng đã xác nhận lúc ${formatDate(item.appliedAtUtc)}` : "Chờ chủ phòng xác nhận cấu hình trước trận"}</p>
        <details className="muted text-xs"><summary className="cursor-pointer">Chi tiết kỹ thuật</summary>
          <p>Cấu hình {item.scenarioConfigId} · {item.scenarioConfigVersion}</p>
          {item.usedFixedFallback && <p>Dự phòng {item.fallbackConfigId} · {item.fallbackConfigVersion}</p>}
          <p>Quy tắc {item.policyVersion} · {item.policyConfigVersion ?? "Mặc định"} · {item.profileTuningVersion ?? "—"} · {item.validity}</p>
          <p>Thông số từ cấu hình · Tốc độ {item.chaseSpeed} · Ngân sách công cụ {item.supportItemBudget}</p>
          <code>{[item.resolutionResult, item.preMatchRule, item.fallbackReasonCode].filter(Boolean).join(" · ")}</code>
        </details>
      </div>)}
    </section>
    <section>
      <h3 className="mb-2 font-semibold">Điều chỉnh trong trận</h3>
      {evidence && <details className="mb-3 rounded border border-[var(--line)] p-3 text-sm">
        <summary className="cursor-pointer font-semibold">Dữ liệu áp lực và điều chỉnh trong trận</summary>
        <div className="mt-2 space-y-2">
          <p>Áp lực · {evidence.pressureStatus === "VERIFIED_COMPLETE" ? "Đã xác minh đầy đủ" : evidence.pressureStatus === "VERIFIED_PARTIAL" ? "Đã xác minh một phần" : "Chưa xác minh được dữ liệu"}
            {evidence.phaseOrdinal != null && ` · Giai đoạn ${evidence.phaseOrdinal}`}</p>
          <details className="muted text-xs">
            <summary className="cursor-pointer">Chi tiết kỹ thuật</summary>
            <p>Dữ liệu đánh giá · Lần điều chỉnh {evidence.sourcePlanRevision ?? "—"} · {evidence.sourcePlanFingerprint ?? "—"} · {evidence.sourceFingerprint ?? "—"}</p>
            {evidence.runtimePlan && <p>Kế hoạch trong trận · Lần điều chỉnh {evidence.runtimePlan.revision ?? "—"} · {evidence.runtimePlan.fingerprint ?? "—"}</p>}
            {evidence.missingChannels.length > 0 && <p>Nguồn dữ liệu còn thiếu · {evidence.missingChannels.join(", ")}</p>}
          </details>
          <p>Mức áp lực chung · {evidence.completeTierStatus === "AVAILABLE" ? "Có đủ dữ liệu để xác định" : "Chưa đủ dữ liệu để xác định"}</p>
          {evidence.players.map((player, index) => <div key={player.userId} className="rounded border border-[var(--line)] p-2">
            <p>Người chơi {index + 1} · {player.verifiedScore != null ? `Điểm áp lực đã xác minh ${formatNumber(player.verifiedScore)}` : player.conservativeLowerBound != null ? `Mức áp lực tối thiểu theo dữ liệu hiện có ${formatNumber(player.conservativeLowerBound)}` : "Chưa xác minh được điểm áp lực"}
              {player.tier != null ? ` · Mức ${player.tier}` : " · Chưa xác định mức"}</p>
            <details className="muted text-xs"><summary>Chi tiết kỹ thuật</summary>
              <p>{player.userId}</p>
              <p>{player.components.map((component) => `${component.channel}: ${adaptiveEvidenceValue(component.value)}`).join(" · ")}</p>
            </details>
          </div>)}
          {evidence.runtimePlan && <div>
            <p>{evidence.runtimePlan.hostApplied ? "Chủ phòng đã xác nhận áp dụng" : "Chưa có xác nhận áp dụng"} · {evidence.runtimePlan.behaviorallyVerified ? "Đã xác minh hiệu ứng trong trận" : "Chưa xác minh hiệu ứng"}</p>
            <ul className="grid gap-1 sm:grid-cols-2">{Object.entries(evidence.runtimePlan.values).map(([key, value]) => <li key={key}>
              {adaptiveParameterLabels[key] ?? "Thông số khác"} · {value == null || !Number.isFinite(value) ? "Chưa có dữ liệu" : formatNumber(value)}
            </li>)}</ul>
          </div>}
          <p>Hỗ trợ thường · {evidence.support.ordinaryActions} · Hỗ trợ khẩn cấp · {evidence.support.emergencyActions}</p>
        </div>
      </details>}
      {audit.sourceStatus && <p className="muted mb-2 text-sm">
        Lần đánh giá gần nhất · {formatDate(audit.sourceStatus.checkedAtUtc)} ·{" "}
        {adaptiveReasons[audit.sourceStatus.reasonCode] ?? "Chưa có diễn giải"}
      </p>}
      {decisions.length === 0 && <p className="muted text-sm">Chưa ghi nhận quyết định điều chỉnh.</p>}
      {audit.hostEvidenceUnavailable && <p className="muted mb-2 text-sm">Tạm thời chưa đọc được dữ liệu xác nhận từ chủ phòng.</p>}
      {decisions.map((item) => {
        const verifiedReceipt = hasVerifiedApplyReceipt(item);
        const behaviorVerified = verifiedReceipt && item.behaviorallyVerified;
        const stage = item.applyStatus === "APPLIED" && !verifiedReceipt ? "APPLIED_WITHOUT_RECEIPT"
          : adaptiveDecisionStage({ ...item, behaviorallyVerified: behaviorVerified });
        const rollback = item.approvalStatus === "APPROVED" &&
          (item.reasonCode === "APPROVED_CHASE_ROLLBACK" || item.reasonCode === "APPROVED_RELATIVE_ROLLBACK");
        return <details key={item.decisionId} className="mb-2 rounded border border-[var(--line)] p-3 text-sm">
            <summary className="cursor-pointer">
              <strong>Lần điều chỉnh {item.planRevision}</strong> · {rollback && (verifiedReceipt ? "Đã hoàn tác có biên nhận · " : "Đề xuất hoàn tác · ")}
              {decisionLabel(item, verifiedReceipt, audit.hostEvidenceUnavailable)}
            </summary>
            <div className="mt-2 space-y-2 break-words">
              <p className="muted">Giai đoạn {item.phaseOrdinal} · {formatDate(item.createdAtUtc)}</p>
              <dl className="grid gap-2 sm:grid-cols-3">
                <div><dt className="muted">Phê duyệt</dt><dd>{item.approvalStatus === "APPROVED" ? "Đã duyệt" : "Giữ nguyên"}</dd></div>
                <div><dt className="muted">Áp dụng</dt><dd>{verifiedReceipt ? "Đã xác nhận" : "Chưa xác nhận"}</dd></div>
                <div><dt className="muted">Hiệu ứng trong trận</dt><dd>{behaviorVerified ? "Đã xác minh" : "Chưa xác minh"}</dd></div>
              </dl>
              {adaptiveReasons[item.reasonCode] && <p>{adaptiveReasons[item.reasonCode]}</p>}
              {item.changes.length > 0 && <p>{verifiedReceipt ? "Thay đổi có biên nhận áp dụng" : item.approvalStatus === "HOLD" ? "Đề xuất bị giữ lại" : "Đề xuất chưa có biên nhận áp dụng hợp lệ"}</p>}
              {item.changes.length > 0
                ? <ul className="list-disc pl-5">{item.changes.map((change) => <li key={change.key}>
                  {adaptiveParameterLabels[change.key] ?? "Thông số khác"} · {change.before} → {change.after}
                </li>)}</ul>
                : <p>{item.changedKey === "SupportTool" ? "Hành động hỗ trợ công cụ." : "Giữ nguyên thông số."}</p>}
              <p>{item.clientObservations.length > 0 ? `Đã có báo cáo quan sát từ máy người chơi · ${item.clientObservations.length} báo cáo` : "Chưa có báo cáo quan sát từ máy người chơi"}</p>
              <p>Biên nhận từ chủ phòng · {verifiedReceipt ? formatDate(item.applyReceipt!.appliedAtUtc) : "Chưa đủ bằng chứng"}</p>
              <details className="muted text-xs">
                <summary className="cursor-pointer">Chi tiết kỹ thuật</summary>
                <p>Quy tắc {item.policyVersion} · {item.catalogVersion} · Lần trước {item.expectedPlanRevision} · Chủ phòng xác nhận lần {item.hostAppliedRevision ?? "—"}</p>
                <p><code>{[stage, item.decisionPoint, item.targetPhaseName, item.approvalStatus, item.applyStatus, item.reasonCode].filter(Boolean).join(" · ")}</code></p>
                {item.clientObservations.map((client) => <p key={client.userId}>{client.userId} · {formatDate(client.observedAtUtc)}</p>)}
                {item.applyReceipt && <p>Biên nhận áp dụng · <code>{item.applyReceipt.receiptId}</code> · Mốc ghi nhận {item.applyReceipt.appliedTick}</p>}
                {item.applyReceipt?.effectEventId && <p>Sự kiện hiệu ứng {item.applyReceipt.effectEventId}</p>}
              </details>
            </div>
        </details>;
      })}
    </section>
    <details>
      <summary className="cursor-pointer font-semibold">Hồ sơ đội</summary>
      {teamProfile ? <>
        <p className="muted mb-2 text-sm">Cập nhật lúc {formatDate(teamProfile.updatedAtUtc)}</p>
        {teamIssue && <StatusBadge status={teamProfile.status.toUpperCase()} />}
        {preview?.seconds != null && <p className="mb-2 text-sm">Thời gian mục tiêu tính lại từ sự kiện gốc. Điểm đã lưu giữ nguyên.</p>}
        {objectiveNote && <p className="mb-2 text-sm">{objectiveNote}</p>}
        <details className="muted mb-2 text-xs"><summary>Chi tiết kỹ thuật</summary>
          {registry && <p>Giai đoạn mục tiêu · {registry}</p>}
          <p>Công thức {teamProfile.profileFormulaVersion} / {teamProfile.teamPerformanceFormulaVersion ?? "—"} · Lần cập nhật {teamProfile.processingRevision}</p>
          <ul>{teamMetrics.map(([label, , status]) => <li key={label}>{label} · <code>{status}</code></li>)}</ul>
        </details>
        <ul className="grid gap-2 text-sm sm:grid-cols-2">
          {teamMetrics.map(([label, value]) => <li key={label}>{label} · {value == null ? "Chưa có dữ liệu" : formatNumber(value)}</li>)}
        </ul>
      </> : <p className="muted text-sm">Chưa có hồ sơ đội cho trận này.</p>}
    </details>
    <section>
      <h3 className="mb-2 font-semibold">Xử lý hồ sơ sau trận</h3>
      {profile ? <div className="space-y-1 text-sm">
        <p><StatusBadge status={profile.status === "COMPLETED" && teamIssue ? teamProfile.status.toUpperCase() : profile.status} /> · {profile.attempts} lượt xử lý</p>
        {profile.profileTuningVersion && <details className="muted"><summary>Chi tiết kỹ thuật</summary><p>Phiên bản cấu hình hồ sơ · {profile.profileTuningVersion}</p></details>}
        {profile.lastError && <p>{reasonLabel(profile.lastError)}</p>}
        {audit.reprocessBlock && audit.reprocessBlock !== "UNAVAILABLE" && <p>Chưa thể xử lý lại.{audit.reprocessBlock !== profile.lastError && " " + reasonLabel(audit.reprocessBlock)}</p>}
        {audit.reprocessBlock === "UNAVAILABLE" && <p>Chưa kiểm tra được dữ liệu trận. Hãy tải lại trang.</p>}
        {profile.lastError && <details className="muted"><summary>Chi tiết kỹ thuật của lỗi</summary><code>{profile.lastError}</code></details>}
        {profile.status === "PENDING" && <p>Dự kiến thử lại {formatDate(profile.nextAttemptAtUtc)}</p>}
        {audit.mayReprocess && <ProfileReprocessButton matchId={matchId} />}
      </div> : <p className="muted text-sm">Chưa có tác vụ xử lý hồ sơ.</p>}
    </section>
    </div>
  </details>;
}
