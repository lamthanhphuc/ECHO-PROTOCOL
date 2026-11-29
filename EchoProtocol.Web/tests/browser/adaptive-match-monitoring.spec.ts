import { expect, test } from "@playwright/test";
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
