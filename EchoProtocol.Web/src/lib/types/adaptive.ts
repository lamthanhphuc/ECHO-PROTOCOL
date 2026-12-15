export interface AdaptiveConfigRef { id: string; version: string }

export interface AdaptiveParameter { baseline: number; tiers: number[] }

export interface AdaptiveConfiguration {
  enabled: boolean;
  survivalLow: number;
  survivalHigh: number;
  noiseLow: number;
  noiseHigh: number;
  minimumSurvivalSamples: number;
  minimumNoiseSamples: number;
  requireFullRoster: boolean;
  fixed: AdaptiveConfigRef | null;
  relief: AdaptiveConfigRef | null;
  increase: AdaptiveConfigRef | null;
  parameters: Record<string, AdaptiveParameter>;
  pilot: {
    allowGodMode?: boolean;
    observationSeconds: number;
    windowSeconds: number;
    evidenceMaxAgeSeconds: number;
    pressureWeights: number[];
    reliefThreshold: number;
    increasePressureCeiling: number;
    downRecoverySeconds: number;
    ordinarySupportQuota: number;
    emergencySupportQuota: number;
    supportCooldownSeconds: number;
    reliefCooldownSeconds: number;
    increaseCooldownSeconds: number;
    tierDwellSeconds: number;
    protectionSeconds: number;
    protectionCooldownSeconds: number;
    protectionQuota: number;
  };
}

export interface AdaptiveAdminData {
  compatibility: string | null;
  compatibilities: string[];
  version: string | null;
  publishedAtUtc: string | null;
  configuration: AdaptiveConfiguration;
  catalog: Record<string, AdaptiveParameter & { baselineLocked: boolean }>;
  options: Array<AdaptiveConfigRef & {
    isFixedFallback: boolean;
    source: string;
    fallbackConfigId: string;
    fallbackConfigVersion: string;
    supportItemBudget: number;
    chaseSpeed: number;
  }>;
  chaseSpeedAdminVerified: boolean;
  pilotEnabled: boolean;
  safety: Record<string, number>;
  history?: { version: string; revision: number; publishedAtUtc: string }[];
}

export interface AdaptivePreview {
  previewFingerprint: string;
  rule: string | null;
  selected: AdaptiveConfigRef;
  reliefChaseFactor?: number | null;
  usedFixedFallback: boolean;
  reason: string | null;
}

export interface AdaptiveMatchAudit {
  evidence?: {
    sourceFingerprint: string | null;
    phaseOrdinal: number | null;
    sourcePlanRevision: number | null;
    sourcePlanFingerprint: string | null;
    pressureComplete: boolean | null;
    pressureStatus: "UNAVAILABLE" | "VERIFIED_PARTIAL" | "VERIFIED_COMPLETE";
    missingChannels: string[];
    completeTierStatus: string;
    players: Array<{
      userId: string;
      verifiedScore: number | null;
      conservativeLowerBound: number | null;
      components: Array<{ channel: string; value: number | null }>;
      tier: number | null;
      tierStatus: string;
    }>;
    runtimePlan: {
      revision: number | null;
      fingerprint: string | null;
      hostApplied: boolean;
      behaviorallyVerified: boolean;
      values: Record<string, number | null>;
    } | null;
    support: { ordinaryActions: number; emergencyActions: number };
  };
  teamProfile?: {
    processingRevision: number; status: string; processingReason: string; telemetryCompleteness: string;
    profileFormulaVersion: string; teamPerformanceFormulaVersion: string | null; updatedAtUtc: string;
    phaseRegistryVersion?: string | null;
    objectivePreview?: { version: string; seconds: number | null; status: string; reason: string } | null;
    objectiveTimeSeconds: number | null; objectiveTimeStatus: string; survivalScore: number | null; survivalStatus: string;
    teamworkScore: number | null; teamworkStatus: string; resourceEfficiencyScore: number | null; resourceStatus: string;
    teamPerformanceScore: number | null; performanceStatus: string;
  } | null;
  baseline?: { source: string; version: string | null; hash: string | null; matchDataPolicy: string; matchPurpose?: string | null; buildVersion?: string | null } | null;
  preMatch: Array<{
    decisionId: string;
    scenarioConfigId: string;
    scenarioConfigVersion: string;
    policyConfigVersion: string | null;
    profileTuningVersion: string | null;
    policyVersion: string;
    resolutionMode: string;
    resolutionResult: string;
    usedFixedFallback: boolean;
    fallbackReasonCode: string | null;
    preMatchRule: string | null;
    fallbackConfigId: string;
    fallbackConfigVersion: string;
    committedAtUtc: string;
    appliedAtUtc: string | null;
    isCurrent: boolean;
    validity: string;
    teamSize: number;
    supportItemBudget: number;
    chaseSpeed: number;
  }>;
  decisions: Array<{
    decisionId: string;
    phaseOrdinal: number;
    decisionPoint: string;
    targetPhaseName: string;
    changedKey: string;
    policyVersion: string;
    catalogVersion: string;
    approvalStatus: string;
    applyStatus: string;
    eligibilityStatus: string;
    isEligible: boolean;
    isRejected: boolean;
    isApproved: boolean;
    isApplied: boolean;
    behaviorallyVerified: boolean;
    reasonCode: string;
    createdAtUtc: string;
    expectedPlanRevision: number;
    planRevision: number;
    hostAppliedRevision: number | null;
    changes: Array<{ key: string; before: number; after: number }>;
    clientObservations: Array<{ userId: string; observedAtUtc: string }>;
    applyReceipt: { receiptId: string; effectEventId: string; appliedTick: number; appliedAtUtc: string } | null;
  }>;
  profile: { status: "PENDING" | "PROCESSING" | "COMPLETED" | "FAILED" | "INVALID" | "INELIGIBLE"; attempts: number; lastError: string; nextAttemptAtUtc: string; profileTuningVersion: string | null } | null;
  mayReprocess: boolean;
  reprocessBlock?: string | null;
  hostEvidenceUnavailable: boolean;
  sourceStatus?: { reasonCode: string; checkedAtUtc: string } | null;
}

export function adaptiveEvidenceValue(value: number | null | undefined): string {
  return value == null || !Number.isFinite(value) ? "UNKNOWN" : String(value);
}

export function adaptiveDecisionStage(item: Pick<AdaptiveMatchAudit["decisions"][number], "approvalStatus" | "applyStatus" | "behaviorallyVerified">): string {
  if (item.approvalStatus === "HOLD") return "REJECTED";
  if (item.approvalStatus !== "APPROVED") return "NOT_APPROVED";
  if (item.applyStatus === "APPLIED" && item.behaviorallyVerified) return "BEHAVIOR_VERIFIED";
  if (item.applyStatus === "APPLIED") return "APPLIED_UNVERIFIED";
  if (item.applyStatus === "PENDING") return "APPROVED_PENDING";
  return "APPROVED_NOT_APPLIED";
}

export const adaptiveParameterLabels: Record<string, string> = {
  DetectionAcquireSeconds: "Thời gian phát hiện (giây)",
  PostChaseCooldownSeconds: "Hồi sau truy đuổi (giây)",
  HearingMultiplier: "Hệ số nghe",
  SearchSeconds: "Thời gian tìm kiếm (giây)",
  ChaseSpeed: "Tốc độ truy đuổi (m/s)",
  SpecialCooldownSeconds: "Hồi chiêu đặc biệt (giây)",
  Zone1MinionCap: "Số quái phụ tối đa ở Khu vực 1",
  Zone2MinionCap: "Số quái phụ tối đa ở Khu vực 2",
  Zone3AdaptiveMinionCap: "Số quái phụ tối đa ở Khu vực 3",
  OptionalToolBudget: "Số suất công cụ tùy chọn",
  ResourceGrade: "Mức ưu tiên bố trí vật phẩm",
  CabinetAmbushEnabled: "Phục kích tủ (0 tắt, 1 bật)",
};

export const adaptiveReasons: Record<string, string> = {
  APPROVED_CHASE_ROLLBACK: "Quay về nấc truy đuổi đã xác nhận trước đó. Chỉ tính hoàn tác sau khi có biên nhận.",
  APPROVED_BASELINE_AT_RELATIVE_LIMIT: "Giữ tốc độ nền vì nấc trước trận bị khóa hoặc vượt giới hạn an toàn.",
  HOLD_CHASE_SPEED_BUILD_UNVERIFIED: "Bản game chưa được xác minh điều chỉnh tốc độ truy đuổi.",
  APPROVED_PREMATCH_RELIEF_CHASE_UNCHANGED: "Giữ tốc độ nền vì nấc giảm bị khóa, vượt giới hạn hoặc lượt điều chỉnh Stalker đã dùng cho thông số khác.",
  HOLD_RELATIVE_CHASE_LIMIT: "Giữ tốc độ hiện hành vì nấc dự kiến vượt giới hạn an toàn hoặc không tạo thay đổi.",
  HOLD_RELATIVE_FIELD_LIMIT: "Giữ nguyên vì nấc dự kiến vượt giới hạn của cấu hình nền.",
  HOLD_MINION_ZONE_INACTIVE: "Giữ nguyên vì đội chưa ở khu vực cần điều chỉnh.",
  HOLD_OPTIONAL_ALREADY_MATERIALIZED: "Giữ nguyên vì suất công cụ đã được phát hoặc vị trí đã được chốt.",
  APPROVED_RELATIVE_ROLLBACK: "Quay về các thông số đã được xác nhận trước đó.",
  HOLD_RELATIVE_FIELD_UNSUPPORTED: "Giữ nguyên vì thông số này chưa được mở cho điều chỉnh tương đối.",
  HOLD_LOCKED_BALANCE_INVALID: "Không điều chỉnh vì không xác minh được cấu hình nền đã khóa.",
  POLICY_DISABLED: "Tính năng điều chỉnh độ khó đang tắt.",
  POLICY_CONFIG_INVALID: "Điều chỉnh trước trận đang tắt hoặc chưa có cấu hình hợp lệ.",
  INPUT_INVALID: "Chưa đủ dữ liệu hồ sơ của đội để điều chỉnh.",
  HOLD_RULE: "Điểm của đội phù hợp với độ khó hiện tại.",
  HOLD_INCREASE_REQUIRES_FULL_ROSTER: "Tăng áp lực yêu cầu hồ sơ đủ điều kiện của toàn đội.",
  NO_APPROVED_NEXT_VALUE: "Chưa có mức điều chỉnh tiếp theo phù hợp.",
  ADAPTIVE_CONFIG_UNAVAILABLE: "Cấu hình đã chọn hiện không còn dùng được.",
  HOLD_PREMATCH_FIXED_FALLBACK: "Trận đã dùng cấu hình dự phòng.",
  HOLD_PREMATCH_V02_UNAVAILABLE: "Chủ phòng chưa nhận được điều chỉnh đã duyệt trước khi trận bắt đầu.",
  HOLD_PREMATCH_CHASE_SPEED_MISMATCH: "Tốc độ đề xuất khác mức đã duyệt trước trận.",
  HOLD_ADMIN_TIER_DISABLED: "Giá trị đề xuất nằm ngoài các nấc đã xuất bản.",
  HOLD_PHASE4_INCREASE: "Giai đoạn cuối trận không cho tăng áp lực.",
  HOLD_GLOBAL_PRESSURE_BUDGET: "Kế hoạch vượt giới hạn một thay đổi tăng áp lực.",
  HOLD_SINGLE_DELTA_REQUIRED: "Một quyết định giữa trận chỉ được đổi một thông số.",
  HOLD_SINGLE_TIER_REQUIRED: "Một quyết định giữa trận chỉ được đổi một nấc.",
  HOLD_ZONE3_SAFE_ENTRY_REQUIRED: "Chỉ tăng số quái phụ ở Khu vực 3 khi đội vào khu vực và điều kiện trong trận cho phép.",
  HOLD_STALKER_COMPOSITE_BUDGET: "Trước trận chỉ đổi một thông số Stalker.",
  HOLD_PRESSURE_HANDOFF_WORLD_NOT_REVERTED: "Hiệu ứng áp lực trước đó chưa được gỡ khỏi trận.",
  HOLD_PREVIOUS_RECEIPT_PENDING: "Quyết định trước đang chờ biên nhận.",
  HOLD_INSUFFICIENT_EVIDENCE: "Bằng chứng trong trận chưa đủ.",
  HOLD_HISTORICAL_OPPORTUNITIES_REQUIRED: "Lịch sử của đội chưa đủ điều kiện tăng áp lực.",
  HOLD_SAFE_WINDOW_CLOSED: "Chưa đến thời điểm phù hợp để điều chỉnh.",
  HOLD_TEAM_OVERLOADED: "Đội đang chịu quá nhiều áp lực hoặc vừa có người gục.",
  HOLD_PACING_COOLDOWN: "Chưa hết thời gian giữ mức hiện tại.",
  HOLD_SUPPORT_QUOTA: "Đã dùng hết lượt hỗ trợ.",
  HOLD_SUPPORT_COOLDOWN: "Chưa đến lúc hỗ trợ tiếp.",
  COMMITTED_EFFECT_FAILED: "Chủ phòng đã áp dụng thay đổi. Hiệu ứng trong trận đang chờ xác nhận.",
};
