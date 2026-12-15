import type { SaleBatch } from "./commerce";

export interface TimedConfig {
  id: string;
  startsAtUtc: string;
  endsAtUtc: string;
  state: "OPEN" | "UPCOMING" | "ENDED" | "UNAVAILABLE" | "OFF_SALE";
  version: number;
}

export interface ShopPromotionConfig extends TimedConfig {
  shopItemId: string;
  itemName: string;
  originalPrice: number;
  price: number;
  purchasesWithOffer?: number;
  creditsPaid?: number;
  creditsDiscounted?: number;
  purchasesBefore?: number | null;
  purchasesDuring?: number | null;
}

export interface ShopPromotionsData {
  items: { itemId: string; itemName: string; price: number }[];
  promotions: ShopPromotionConfig[];
}

export interface GameAnnouncement extends TimedConfig {
  titleVi: string;
  titleEn: string;
  bodyVi: string;
  bodyEn: string;
  eventGiftId?: string | null;
  blocksNewMatches?: boolean;
  readCount: number;
}

export interface MatchContent {
  entries: { map: string; mode: string; monster: string; route: string }[];
  difficulties: string[];
  gameVersions: string[];
}

export type EconomyHistoryAction = "REWARD_SAVE" | "SHOP_SALE_BATCH_NEW" | "SHOP_SALE_BATCH_END";
export type EconomySnapshot = Record<string, string | number | boolean | null>;

export interface EconomyAuditPage {
  items: {
    id: string; action: EconomyHistoryAction; targetId: string; adminUserId: string; adminName: string | null;
    createdAtUtc: string; itemName: string | null; reason: string | null;
    before: EconomySnapshot | null; after: EconomySnapshot | null;
  }[];
  page: number;
  totalPages: number;
  totalItems: number;
}

export interface EconomyData {
  walletTelemetry?: {
    days: number; fromUtc?: string; throughUtc?: string; playerLimit: number; eventLimit: number; players: number;
    playersTruncated: boolean; ledgerTruncated: boolean; grantsTruncated: boolean; unlockEventsTruncated: boolean;
    walletP50: number | null; walletP90: number | null; timeBasis: string;
    experienceSources: { gameplay: number; admin: number; adminGrants: number; adminTruncated: boolean };
    flows: { source: string; credits: number; transactions: number }[];
    purchasesByCategory: { category: string; creditsSpent: number; purchases: number }[];
    cohorts: { matchesInWindow: string; players: number; walletP50: number | null; walletP90: number | null; gameplayCredits: number; purchases: number }[];
    unlocks: { userId: string; itemId: string; itemName: string; requiredLevel: number; unlockedAtUtc: string;
      price: number; priceWasSnapshotted: boolean; walletAtUnlock: number; affordabilityRatio: number | null;
      externalFundsBeforeUnlock: boolean; adminExperienceBeforeUnlock: boolean; historyComplete: boolean; minutesToUnlock: number | null; unlockGapWallMinutes: number | null }[];
  };
  availableItems?: { itemId: string; itemName: string; category: string; price: number; description: string }[];
  items: { itemId: string; itemName: string; description: string; category: string; price: number; requiredLevel: number; isActive: boolean; updatedAtUtc: string; saleStartsAtUtc: string | null; saleEndsAtUtc: string | null; dailyRentalLimit?: number | null }[];
  itemUsage?: Record<string, { holders: number; equipped: number }> | null;
  toolRentalSoldToday?: Record<string, number>;
  toolRentalCountLast30Days?: Record<string, number>;
  toolRentalStatsLast30Days?: Record<string, { creditsSpent: number; observed: number; repeated: number }>;
  batchPage?: number; batchPages?: number; batchItemId?: string | null;
  saleBatches?: { id: string; shopItemId: string; startsAtUtc: string; endsAtUtc: string; endedEarlyAtUtc?: string | null;
    returnToRegularSale?: boolean; quantity: number; soldCount: number; state: SaleBatch["state"];
    purchases?: number; creditsCollected?: number }[];
  availabilityHistory?: { id: string; targetId: string; action: string; reason: string; createdAtUtc: string; adminUserId?: string }[];
  proposals: {
    id: string; itemId: string; previousPrice: number; proposedPrice: number;
    previousRequiredLevel?: number | null; proposedRequiredLevel?: number | null;
    reason: string; status: string; proposedByUserId: string; proposedAtUtc: string;
    reviewedByUserId: string | null; reviewedAtUtc: string | null; reviewReason: string | null;
  }[];
  rewards?: Record<"participation" | "objective" | "win" | "survival" | "contribution" | "disconnected" | "maximum", number> & {
    policyKey: "REWARD_V1" | "REWARD_V2" | "REWARD_V3";
    baseMinutes: number;
    sciFiReferenceMinutes: number;
    floodedReferenceMinutes: number;
    purgeReferenceMinutes: number;
    easyMultiplier: number;
    hardMultiplier: number;
    v3LossCreditsPerMinute: number;
    v3LossExperiencePerMinute: number;
    lossCapCreditsPerMinute: number;
    rescueBonusCredits: number;
    objectiveActionCap: number;
    rescueActionCap: number;
    oneActionTeamPercent: number;
    twoActionTeamPercent: number;
    fullTeamPercent: number;
    winExperience: number;
    objectiveExperience: number;
    contributionExperience: number;
    survivalExperience: number;
    lossExperiencePerMinute: number;
    effectiveAtUtc: string;
  };
  rewardPolicy: string;
  maximumCurrencyPerMatch: number;
  rewardAudit?: {
    days: number; complete: number; pending: number; missing: number; xpSamples: number; experience: number;
    progression?: {
      experienceTotals?: { gameplay: number; admin: number };
      milestones: { level: number; players: number; matchPlayers: number; adminPlayers: number }[];
      cosmetics: { rewardKey: string; name: string; received: number; inPeriod: number }[];
    };
    missingMatches: { matchId: string; mapId: string | null; difficulty: string | null; endedAtUtc: string; expected: number; received: number }[];
    groups: { mapId: string | null; mode: string | null; difficulty: string | null; credits: number;
      receipts: number; experience: number; xpSamples: number }[];
  } | null;
  rewardTelemetry?: { days: number; limit: number; truncated: boolean;
    normalExpeditionWinCreditsMedian?: number | null; normalExpeditionWinGrants?: number; cohorts: {
    mapId: string | null; difficulty: string | null; playerCount: number; rewardPolicyVersion: string | null;
    matches: number; eligibleWins: number; medianWinMinutes: number | null; suggestedReferenceMinutes: number | null;
    creditsPerPlayerHour: number; xpPerPlayerHour: number;
  }[] };
}
