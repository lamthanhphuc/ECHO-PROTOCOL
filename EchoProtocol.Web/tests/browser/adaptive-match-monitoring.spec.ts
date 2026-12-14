import { expect, test } from "@playwright/test";
import { createRequire } from "node:module";
import { readFileSync } from "node:fs";
import path from "node:path";
import ts from "typescript";
import type { AdaptiveMatchAudit } from "../../src/lib/types/adaptive";
import { adaptiveDecisionStage, adaptiveEvidenceValue } from "../../src/lib/types/adaptive";

test("adaptive monitoring keeps unknown evidence distinct from zero", () => {
  expect(adaptiveEvidenceValue(null)).toBe("UNKNOWN");
  expect(adaptiveEvidenceValue(undefined)).toBe("UNKNOWN");
  expect(adaptiveEvidenceValue(0)).toBe("0");
});

test("adaptive action monitoring does not report an unverified Applied effect", () => {
  expect(adaptiveDecisionStage({ approvalStatus: "APPROVED", applyStatus: "APPLIED", behaviorallyVerified: false }))
    .toBe("APPLIED_UNVERIFIED");
  expect(adaptiveDecisionStage({ approvalStatus: "APPROVED", applyStatus: "APPLIED", behaviorallyVerified: true }))
    .toBe("BEHAVIOR_VERIFIED");
  expect(adaptiveDecisionStage({ approvalStatus: "HOLD", applyStatus: "NOT_APPLICABLE", behaviorallyVerified: false }))
    .toBe("REJECTED");
});

test("adaptive match panel distinguishes unknown evidence and applied parameters from verified gameplay", async ({ page }) => {
  const require = createRequire(path.join(process.cwd(), "package.json"));
  const loader = require("node:module") as {
    _extensions: Record<string, (module: { _compile: (source: string, filename: string) => void }, filename: string) => void>;
    _resolveFilename: (...args: unknown[]) => string;
  };
  for (const extension of [".ts", ".tsx"]) loader._extensions[extension] = (module, filename) => {
    const source = readFileSync(filename, "utf8");
    module._compile(ts.transpile(source, {
      jsx: ts.JsxEmit.ReactJSX,
      module: ts.ModuleKind.CommonJS,
      target: ts.ScriptTarget.ES2020,
      esModuleInterop: true,
    }), filename);
  };
  const originalResolve = loader._resolveFilename;
  loader._resolveFilename = function (request, parent, isMain, options) {
    const resolved = typeof request === "string" && request.startsWith("@/")
      ? path.join(process.cwd(), "src", request.slice(2)) : request;
    return originalResolve.call(this, resolved, parent, isMain, options);
  };
  const React = require("react") as typeof import("react");
  const { renderToStaticMarkup } = require("react-dom/server") as typeof import("react-dom/server");
  const { AdaptiveMatchPanel } = require(path.join(process.cwd(), "src/components/admin/adaptive-match-panel.tsx")) as {
    AdaptiveMatchPanel: (props: { audit: AdaptiveMatchAudit; matchId: string }) => React.ReactElement;
  };
  const audit = {
    baseline: null,
    preMatch: [],
    decisions: [{ decisionId: "decision-1", phaseOrdinal: 1, decisionPoint: "SAFE_WINDOW", targetPhaseName: "CORE_COLLECTION",
      changedKey: "ChaseSpeed", policyVersion: "policy", catalogVersion: "catalog", approvalStatus: "APPROVED", applyStatus: "APPLIED",
      eligibilityStatus: "APPROVED", isEligible: true, isRejected: false, isApproved: true, isApplied: true, behaviorallyVerified: false,
      reasonCode: "", createdAtUtc: "2026-11-29T00:00:00Z", expectedPlanRevision: 1, planRevision: 2, hostAppliedRevision: 2,
      changes: [{ key: "ChaseSpeed", before: 7.5, after: 7 }], clientObservations: [],
      applyReceipt: { receiptId: "receipt-1", effectEventId: "effect-1", appliedTick: 10, appliedAtUtc: "2026-11-29T00:00:00Z" } }],
    evidence: { sourceFingerprint: null, phaseOrdinal: 1, sourcePlanRevision: 1, sourcePlanFingerprint: null,
      pressureComplete: false, pressureStatus: "VERIFIED_PARTIAL", missingChannels: ["ResourceAccess"], completeTierStatus: "UNAVAILABLE",
      players: [{ userId: "player-1", verifiedScore: null, conservativeLowerBound: .24,
        components: [{ channel: "Stalker", value: null }, { channel: "Resource", value: null }], tier: null, tierStatus: "UNAVAILABLE" }],
      runtimePlan: { revision: 2, fingerprint: "private-plan", hostApplied: true, behaviorallyVerified: false,
        values: { ChaseSpeed: null, SearchSeconds: 0 } }, support: { ordinaryActions: 0, emergencyActions: 0 } },
    profile: null, teamProfile: null, mayReprocess: false, hostEvidenceUnavailable: false,
  } as AdaptiveMatchAudit;
  await page.setContent(renderToStaticMarkup(React.createElement(AdaptiveMatchPanel, { audit, matchId: "match-1" })));
  await page.getByText("Cấu hình và điều chỉnh độ khó").click();
  await page.getByText("Dữ liệu áp lực và điều chỉnh trong trận").click();
  await expect(page.getByText(/Mức áp lực tối thiểu theo dữ liệu hiện có 0,24/)).toBeVisible();
  await expect(page.getByText("Tốc độ truy đuổi (m/s) · Chưa có dữ liệu")).toBeVisible();
  await expect(page.getByText("Thời gian tìm kiếm (giây) · 0")).toBeVisible();
  await expect(page.getByText("private-plan", { exact: false })).toBeHidden();
  await expect(page.getByText("Stalker: UNKNOWN", { exact: false })).toBeHidden();
  await page.getByText("Lần điều chỉnh 2", { exact: true }).click();
  await expect(page.locator("summary").filter({ hasText: "Đã áp dụng · Chưa xác minh hiệu ứng" })).toBeVisible();
  await expect(page.getByText(/APPLIED_UNVERIFIED/)).toBeHidden();
  await page.setContent(renderToStaticMarkup(React.createElement(AdaptiveMatchPanel, { audit, matchId: "match-1" })).replaceAll("<details", "<details open"));
  await expect(page.locator("body")).toContainText("UNKNOWN");
  await expect(page.locator("body")).toContainText("APPLIED_UNVERIFIED");
  await expect(page.locator("body")).toContainText("Đã áp dụng · Chưa xác minh hiệu ứng");
  await expect(page.locator("body")).toContainText("Thay đổi có biên nhận áp dụng");
  await expect(page.locator("body")).not.toContainText("BEHAVIOR_VERIFIED");

  const decision = audit.decisions[0];
  decision.reasonCode = "APPROVED_RELATIVE_ROLLBACK";
  decision.behaviorallyVerified = true;
  const verifiedReceipt = decision.applyReceipt!;
  for (const partial of [
    { ...verifiedReceipt, appliedTick: -1 },
    { ...verifiedReceipt, effectEventId: "00000000-0000-0000-0000-000000000000" },
    { ...verifiedReceipt, receiptId: "" },
  ]) {
    decision.applyReceipt = partial;
    await page.setContent(renderToStaticMarkup(React.createElement(AdaptiveMatchPanel, { audit, matchId: "match-1" })));
    await expect(page.locator("body")).not.toContainText("BEHAVIOR_VERIFIED");
    await expect(page.locator("body")).toContainText("APPLIED_WITHOUT_RECEIPT");
  }
  decision.applyReceipt = null;
  await page.setContent(renderToStaticMarkup(React.createElement(AdaptiveMatchPanel, { audit, matchId: "match-1" })).replaceAll("<details", "<details open"));
  await expect(page.locator("body")).toContainText("Đề xuất hoàn tác");
  await expect(page.locator("body")).toContainText("APPLIED_WITHOUT_RECEIPT");
  await expect(page.locator("body")).not.toContainText("BEHAVIOR_VERIFIED");

  decision.applyReceipt = verifiedReceipt;
  await page.setContent(renderToStaticMarkup(React.createElement(AdaptiveMatchPanel, { audit, matchId: "match-1" })).replaceAll("<details", "<details open"));
  await expect(page.locator("body")).toContainText("Đã hoàn tác có biên nhận");
  await expect(page.getByText("Biên nhận áp dụng · receipt-1 · Mốc ghi nhận 10")).toBeVisible();
  await expect(page.getByText("Sự kiện hiệu ứng effect-1")).toBeVisible();
  await expect(page.getByText("Chưa có báo cáo quan sát từ máy người chơi")).toBeVisible();
  await expect(page.locator("body")).toContainText("BEHAVIOR_VERIFIED");
});
