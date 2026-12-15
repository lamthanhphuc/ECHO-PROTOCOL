import { createServer } from "node:http";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";

// Production-mode Web tests only: no QA/production backend or persisted database.
const source = readFileSync(new URL("../../../src/content/policies.json", import.meta.url));
const bundle = JSON.parse(source);
let version = bundle.bundleVersion;
let acceptedVersion = null;
let submissions = [];
const itemId = "12000000-0000-0000-0000-000000000001";
const item = { itemId, name: "Field Scanner", category: "TEAM_TOOL", description: "Scanner fixture", price: 30, requiredLevel: 1 };
const batchId = "13100000-0000-0000-0000-000000000099";
const outfitId = "13100000-0000-0000-0000-000000000098";
let imageOverride = null;
let limitedSold = false;
let adminSaleBatches = [];
let storefrontSale = null;
const eventGiftId = "76c18478-a496-4312-91de-112233445566";
const eventReceiptId = "76c18478-a496-4312-91de-000000000001";
let eventGift = null;
let eventClaim = null;
const promotionId = "d777b308-983d-43d4-b5cd-cdf7f380a905";
const promoReceiptId = "d777b308-983d-43d4-b5cd-cdf7f380a906";
const announcementId = "2d3d780a-b976-4a9c-a7b6-8ab5341d1055";
let promotion = null;
let promotedPurchase = false;
let announcement = null;
let requireCommerceConsent = false;
let owned = false;
let rentalLimit = null;
let rentalSold = 0;
let rentalExpiry = null;
const economyAdminId = "14000000-0000-0000-0000-000000000199";
const rewardDefaults = {
  policyKey: "REWARD_V3", effectiveAtUtc: "0001-01-01T00:00:00",
  participation: 0, disconnected: 0, maximum: 320, win: 150, objective: 70, contribution: 70, survival: 10,
  rescueBonusCredits: 10, winExperience: 75, objectiveExperience: 50, contributionExperience: 25, survivalExperience: 25,
  objectiveActionCap: 4, rescueActionCap: 2, oneActionTeamPercent: 50, twoActionTeamPercent: 75, fullTeamPercent: 100,
  baseMinutes: 20, sciFiReferenceMinutes: 20, floodedReferenceMinutes: 20, purgeReferenceMinutes: 20,
  easyMultiplier: 0.9, hardMultiplier: 1.15, lossCapCreditsPerMinute: 2, lossExperiencePerMinute: 1,
  v3LossCreditsPerMinute: 4, v3LossExperiencePerMinute: 2,
};
let rewardSettings = { ...rewardDefaults };
let economyProposals = [];
let economyAudit = [];
function auditEconomy(action, targetId, itemName, reason, before, after) {
  economyAudit.unshift({ id: "audit-" + economyAudit.length, action, targetId, itemName,
    adminUserId: economyAdminId, adminName: "Quản trị QA", createdAtUtc: "2026-12-09T06:30:00Z", reason, before, after });
}
let toolLevel = 1;
let toolPrice = item.price;
let includeCatalogImages = false;
let toolUpdatedAt = "2026-12-01T00:00:00Z";
let loadoutRevision = 0;
let teamTools = [];
const opsRoomId = "14000000-0000-0000-0000-000000000001";
const opsMatchId = "14000000-0000-0000-0000-000000000002";
const opsPlayerId = "14000000-0000-0000-0000-000000000003";
const opsGuestId = "14000000-0000-0000-0000-000000000004";
const opsTime = "2026-12-08T10:00:00Z";
let ops = null;
let includeUnityDefaults = false;
let fixedWebEnabled = true;
let fixedChanges = [];
let auditRead = null;
const paged = (items) => ({ items, page: 1, totalPages: 1 });
const opsPlayer = () => ({ userId: opsPlayerId, username: ops.username ?? "host-qa", displayName: "Host QA",
  role: "PLAYER", status: ops.locked ? "LOCKED" : "ACTIVE", level: 3, walletBalance: ops.balance, totalMatches: 0, totalWins: 0,
  createdAtUtc: opsTime, isConnectedToSession: false, hasRecentGameHeartbeat: true, lastGameHeartbeatAtUtc: opsTime,
  lastSessionActivityAtUtc: "2026-12-08T06:50:00Z" });
const opsAdmin = { userId: "14000000-0000-0000-0000-000000000099", username: "Admin QA", displayName: "Admin QA",
  role: "ADMIN", status: "ACTIVE", level: null, walletBalance: null, totalMatches: null, totalWins: null, createdAtUtc: opsTime };
const opsRoomActive = () => !ops.closed && !ops.expiredRoom;
const opsMatchActive = () => opsRoomActive() && !ops.expiredMatch && !ops.salvage;
const opsRoom = () => ({ roomInstanceId: opsRoomId, fusionSessionName: "room-qa",
  hostUserId: opsPlayerId, hostUsername: "host-qa", region: "auto", matchPublished: true, currentMatchId: ops.closed ? null : opsMatchId,
  createdAtUtc: opsTime, activatedAtUtc: opsTime, leaseExpiresAtUtc: ops.expiredRoom ? opsTime : new Date(Date.now() + 600_000).toISOString(),
  matchInProgress: ops.inProgress && opsMatchActive(),
  closedAtUtc: ops.closed ? ops.closedAtUtc ?? opsTime : null, closeReason: ops.closed ? ops.closed : null, hostExecutedAtUtc: ops.acknowledgedAtUtc ?? null, adminCloseRequested: !!ops.closed && !ops.naturalClose });
const opsOldRoomId = "14000000-0000-0000-0000-000000000091";
const opsOldMatchId = "14000000-0000-0000-0000-000000000092";
const opsOldRoom = () => ({ ...opsRoom(), roomInstanceId: opsOldRoomId, hostUsername: "old-host-qa",
  closedAtUtc: opsTime, currentMatchId: null, matchInProgress: false, createdAtUtc: "2026-12-07T10:00:00Z" });
const opsMatch = () => ({ matchId: opsMatchId, roomSessionId: opsRoomId, fusionSessionName: "room-qa", hostUsername: "host-qa",
  hostUserId: opsPlayerId, mapId: ops.legacyMetadata ? "OLD_MAP_INTERNAL" : ops.salvage ? "Salvage_SciFi" : "SciFi",
  difficulty: ops.legacyMetadata ? "OLD_DIFFICULTY_INTERNAL" : "NORMAL", playerCount: 2, connectedCount: 2,
  isLive: opsMatchActive(), wasStopped: !!ops.stopped,
  status: ops.stopped || ops.salvage ? "Ended" : ops.inProgress ? "InMatch" : "Lobby", startedAtUtc: opsTime,
  ...(ops.legacyMetadata && { balanceSource: "REMOTE_FIXED", balanceVersion: "OLD_CONFIGURATION_INTERNAL" }),
  ...(ops.salvage && { endedAtUtc: "2026-12-08T10:10:00Z", outcome: "WIN", durationSeconds: 600, rewardStatus: "Pending" }) });
const opsProfileJobs = () => ops.profileIssues ? [
  { matchId: opsMatchId, mapId: opsMatch().mapId, roomCode: "room-qa", status: ops.jobStatus ?? "FAILED", attempts: 20,
    hasMatch: true, lastError: ops.jobError ?? "TERMINAL_TELEMETRY_MISSING", endedAtUtc: opsTime },
  { matchId: opsOldMatchId, mapId: null, roomCode: null, status: "EXPIRED", attempts: 2,
    hasMatch: false, lastError: "DbUpdateException", endedAtUtc: null },
] : [];

const fixedConfigs = [
  { mapId: "SciFi", version: "fixture-expedition", isActive: true },
  { mapId: "Scene_B", version: "fixture-purge", isActive: true },
  { mapId: "Salvage_SciFi", version: "fixture-salvage", isActive: true },
  { mapId: "Salvage_SciFi", version: "fixture-draft", isActive: false },
].map(config => ({ ...config, difficulty: "NORMAL", hasBeenActivated: config.isActive, createdAtUtc: opsTime,
  isArchived: false, contentHash: "fixture-config-hash", protocolVersion: config.mapId === "Salvage_SciFi" ? "SALVAGE-1" : "RFB-1" }));
const archivedConfig = { ...fixedConfigs[0], version: "fixture-archived", isActive: false, isArchived: true };
const generatedConfig = { ...archivedConfig, version: "cfg-20261210033000-1234567890abcdef1234567890abcdef" };
const fixedVersions = () => [...fixedConfigs, archivedConfig, generatedConfig];
const salvageRules = {
  daySeconds: 600, baseQuota: 190, earlyQuotaStep: 40, lateQuotaStep: 25, lootBudgetPercent: 190,
  prices: Array(5).fill(100), dailyStock: Array(5).fill(1), runLimits: Array(5).fill(2),
  mainLimit: 3, minionLimit: 6, mainSecondDay: 5, mainThirdDay: 8, minionIncreaseDays: [3, 5, 8],
  mainDamage: [25, 30, 35, 2], minionDamagePercent: 100, fixedProgression: true,
};
const adaptiveConfig = {
  enabled: true, survivalLow: 30, survivalHigh: 70, noiseLow: 30, noiseHigh: 70,
  minimumSurvivalSamples: 3, minimumNoiseSamples: 3, requireFullRoster: false,
  fixed: { id: "fixed", version: "1" }, relief: null, increase: null, parameters: {},
  pilot: {
    observationSeconds: 60, windowSeconds: 90, evidenceMaxAgeSeconds: 8, pressureWeights: [.2, .2, .2, .2, .2],
    reliefThreshold: .5, increasePressureCeiling: .2, downRecoverySeconds: 30,
    ordinarySupportQuota: 1, emergencySupportQuota: 1, supportCooldownSeconds: 120,
    reliefCooldownSeconds: 120, increaseCooldownSeconds: 180, tierDwellSeconds: 20,
    protectionSeconds: 15, protectionCooldownSeconds: 120, protectionQuota: 1,
  },
};

let reconciliation = null;
const orderId = "16000000-0000-0000-0000-000000000001";
const creditId = "16000000-0000-0000-0000-000000000002";
const purchaseReceiptId = "16000000-0000-0000-0000-000000000003";
const purchaseId = "16000000-0000-0000-0000-000000000004";
const itemPaymentId = "16000000-0000-0000-0000-000000000006";
const paidHoldingId = "16000000-0000-0000-0000-000000000007";
const transactionAccount = { userId: opsPlayerId, username: "host-qa", displayName: "Host QA" };
const purchaseRow = { ...transactionAccount, purchaseId, shopItemId: outfitId, shopItemName: "Limited Coat",
  category: "CHARACTER_OUTFIT", status: "COMPLETED", walletTransactionId: purchaseReceiptId, priceAtPurchase: 50, createdAtUtc: opsTime };
const template = { itemId: "13000000-0000-0000-0000-000000000001", itemName: "Jammo", description: "Expedition unit", category: "CHARACTER", price: 600 };
const purchases = [
  { ...purchaseRow, purchaseId: "16000000-0000-0000-0000-000000000008", shopItemId: itemId,
    shopItemName: item.name, category: item.category, expiresAtUtc: "2026-12-09T10:00:00Z", walletTransactionId: "16000000-0000-0000-0000-000000000009" },
  purchaseRow,
  { ...purchaseRow, purchaseId: "16000000-0000-0000-0000-000000000010", shopItemId: "12000000-0000-0000-0000-000000000002",
    shopItemName: "Noise Maker", category: "TEAM_TOOL", priceAtPurchase: 0, walletTransactionId: "16000000-0000-0000-0000-000000000011" },
];
const creditRow = { ...transactionAccount, transactionId: creditId, type: "PAYMENT_FULFILLMENT",
  amount: 100, balanceBefore: 10, balanceAfter: 110, reference: orderId, description: "WALLET_COIN_100", createdAtUtc: opsTime };
const paymentOrder = () => ({ ...transactionAccount, paymentOrderId: orderId,
  productReference: reconciliation.changedPack ? "RECONCILIATION_PACK" : "WALLET_COIN_100",
  walletCreditAmount: reconciliation.changedPack ? 100 : undefined,
  provider: "PAYOS", providerOrderId: "provider-order-fixture", providerTransactionId: "provider-event-fixture",
  purpose: "WALLET_CREDIT", amount: 15000, currency: "VND", status: reconciliation.fulfilled ? "FULFILLED" : "PAID",
  isWalletTopUp: true, creditsCredited: reconciliation.fulfilled ? 100 : null,
  paidAtUtc: opsTime, fulfilledAtUtc: reconciliation.fulfilled ? opsTime : null, createdAtUtc: opsTime, updatedAtUtc: opsTime });
const portalOrderId = "17000000-0000-0000-0000-000000000001";
const portalLedgerId = "17000000-0000-0000-0000-000000000002";
let packages;
const portalProducts = [500, 750].map(walletCredit => ({ productReference: "WALLET_COIN_" + walletCredit,
  walletCredit, displayName: "Credit pack " + walletCredit, amount: walletCredit * 40, currency: "VND", provider: "PAYOS" }));
let portalProfileMode = "normal";
let portalWalletFilter = {};
const portalRewards = [{ rewardKey: "fixture-reward", category: "PROFILE_BADGE", displayName: "Dấu ấn người chơi",
  requiredLevel: 2, owned: true, equipped: false, grantedAtUtc: opsTime }];
function initialPackages() {
  return { items: portalProducts.map(p => ({ ...p, revision: 0, isActive: true })),
    page: 1, totalPages: 1, history: [] };
}
const portalOrder = { paymentOrderId: portalOrderId, productReference: portalProducts[0].productReference,
  purpose: "WALLET_CREDIT", status: "PAID", fulfillmentKind: "WALLET_CREDIT", walletCreditAmount: 500,
  amount: portalProducts[0].amount, currency: "VND", provider: "PAYOS", createdAtUtc: opsTime, paidAtUtc: opsTime };
const portalEntry = { id: portalLedgerId, type: "EVENT_GIFT", itemName: "Quà cuối tuần", amount: 75,
  balanceBefore: 200, balanceAfter: 275, createdAtUtc: opsTime, eventGiftTitle: "Quà cuối tuần", referenceId: eventGiftId, purchase: null };

const equipped = () => ({ revision: loadoutRevision, character: null, outfit: null, pet: null, petSkin: null, teamTools });
const hash = () => createHash("sha256").update(version).digest("hex");
createServer(async (request, response) => {
  response.setHeader("Connection", "close");
  const url = new URL(request.url, "http://127.0.0.1");
  const path = url.pathname;
  const subject = request.headers.authorization?.split(".")[1];
  const claims = subject ? JSON.parse(Buffer.from(subject, "base64url").toString()) : null;
  const portalPlayer = claims?.sub === "portal-fixture" && claims.role === "PLAYER";
  const commerce = claims?.sub === "commerce-fixture";
  const admin = claims?.sub === "commerce-admin-fixture" && claims.role === "ADMIN";
  const reconciliationAdmin = claims?.sub === "reconciliation-fixture" && claims.role === "ADMIN";
  let body = "";
  for await (const part of request) body += part;
  const input = body ? JSON.parse(body) : {};
  let data = null, status = 200, errorCode = null;
  if ((admin || portalPlayer) && path === "/api/auth/logout-current" && request.method === "POST") {
    if (ops) ops.writes.push({ path });
    if (auditRead?.path === path) status = auditRead.status;
    data = true;
  } else if (admin && path === `/api/admin/shop/items/${itemId}/image` && request.method === "POST") {
    imageOverride = input.image ?? null;
    data = { saved: true };
  } else if (path === `/api/shop/items/${itemId}/image` && imageOverride) {
    data = { image: imageOverride };
  } else if (admin && request.method === "GET" && ops?.reports?.[path] && auditRead?.path !== path) {
    data = ops.reports[path];
    if (path.endsWith("/quality")) {
      ops.qualityQuery = Object.fromEntries(url.searchParams);
      const { version, build } = ops.qualityQuery;
      const builds = data.builds.filter(row => (!version || row.version === version) && (!build || row.buildId === build));
      if (builds.length !== data.builds.length) data = { ...data, builds, players: builds[0]?.players ?? 0, pingP95: builds[0]?.pingP95 };
    }
  } else if ((admin || reconciliationAdmin) && path === "/api/admin/finance" && auditRead?.path !== path) {
    const days = Number(url.searchParams.get("days")) || 30;
    const fromUtc = new Date(Date.UTC(2026, 11, 10 - days, -7)).toISOString().replace(".000Z", "Z");
    const toUtc = "2026-12-09T00:00:00Z";
    const rows = purchases.filter(row => row.createdAtUtc >= fromUtc && row.createdAtUtc <= toUtc &&
      (!url.searchParams.has("userId") || url.searchParams.get("userId") === row.userId));
    const empty = days === 1;
    const spending = rows.map(row => ({ itemId: row.shopItemId, name: row.shopItemName, category: row.category,
      creditsSpent: row.priceAtPurchase, purchases: 1 }));
    const creditsSpent = rows.reduce((sum, row) => sum + row.priceAtPurchase, 0);
    data = {
      fromUtc, toUtc,
      paidTotals: [{ currency: "VND", orders: 2, amount: 50000, payers: 2 }],
      creditsAdded: 500, creditsSpent, purchaseCount: rows.length,
      topItems: spending,
      awaitingCreditsCount: 1, awaitingCredits: [{ paymentOrderId: orderId, username: "Player QA", userId: opsPlayerId,
        currency: "VND", amount: 30000, paidAtUtc: opsTime }],
      withoutPurchaseCount: 1, withoutPurchase: [{ userId: opsGuestId, username: "Other QA",
        creditsAdded: 500, balance: 500, lastTopUp: opsTime }],
    };
    if (empty) Object.assign(data, { paidTotals: [], creditsAdded: 0,
      creditsSpent: 0, purchaseCount: 0, topItems: [], awaitingCreditsCount: 0, awaitingCredits: [],
      withoutPurchaseCount: 0, withoutPurchase: [] });
    if (url.searchParams.get("details") === "true") {
      data.rentalCreditsSpent = rows.filter(row => row.expiresAtUtc && row.category === "TEAM_TOOL").reduce((sum, row) => sum + row.priceAtPurchase, 0);
      data.itemSpending = spending;
    }
    if (url.searchParams.get("details") === "true") data.detail = {
      paymentStatuses: empty ? [] : [{ status: "PAID", orders: 1 }, { status: "FULFILLED", orders: 1 },
        { status: "FAILED", orders: 1 }, { status: "PENDING_PAYMENT", orders: 1 }],
      paidByDay: empty ? [] : [{ day: "2026-12-08", currency: "VND", amount: 50000 }],
      walletByDay: empty ? [] : [
        { day: "2026-12-08", type: "PAYMENT_FULFILLMENT", inflow: 500, outflow: 0 },
        { day: "2026-12-08", type: "MATCH_REWARD", inflow: 100, outflow: 0 },
        { day: "2026-12-08", type: "EVENT_GIFT", inflow: 25, outflow: 0 },
        { day: "2026-12-08", type: "PURCHASE", inflow: 0, outflow: creditsSpent },
      ],
      walletBalance: 525,
      creditPostingTime: empty ? { samples: 0, averageSeconds: null } : { samples: 2, averageSeconds: 85 },
      paymentSuccess: empty ? { successful: 0, resolved: 0 } : { successful: 2, resolved: 3 },
      topUpActivity: empty ? { firstTime: 0, repeat: 0, firstTopUpTime: { samples: 0, averageSeconds: null },
        repeatTopUpTime: { samples: 0, averageSeconds: null }, payerTopUps: [], topPackages: [] }
        : { firstTime: 1, repeat: 1, firstTopUpTime: { samples: 1, averageSeconds: 93600 },
          repeatTopUpTime: { samples: 1, averageSeconds: 1800 },
          payerTopUps: [{ userId: opsPlayerId, username: "Player QA", currency: "VND", periodAmount: 30000, lifetimeAmount: 85000 }],
          topPackages: [
          { productReference: "HISTORICAL_PACK", orders: 1, minCredits: 750, maxCredits: 750 },
          { productReference: "WALLET_COIN_500", orders: 1, minCredits: null, maxCredits: null },
        ] },
    };
  } else if (path === "/__audit-read" && request.method === "POST") {
    auditRead = input.path ? { path: input.path, status: input.status ?? 200, delay: input.delay ?? 0, empty: input.empty === true } : null;
    data = {};
  } else if (auditRead?.path === path && request.method === "GET") {
    const read = auditRead;
    if (read.delay) await new Promise(resolve => setTimeout(resolve, read.delay));
    status = read.status;
    if (status === 200) data = read.empty ? paged([]) : paged([opsPlayer()]);
  } else if (path === "/__portal") {
    if (request.method === "POST") { portalProfileMode = input.mode ?? "normal"; portalWalletFilter = {}; }
    data = portalWalletFilter;
  } else if (ops && path === "/__operations/ack" && request.method === "POST") {
    ops.acknowledgedAtUtc = new Date().toISOString();
    data = opsRoom();
  } else if (path === "/__operations") {
    if (request.method === "POST") ops = { isFlagged: !!input.isFlagged, objective: input.objective, jobStatus: input.jobStatus, closed: input.naturalClose ? "ROOM_LEASE_EXPIRED" : input.oldClose ? "ADMIN" : null, naturalClose: !!input.naturalClose,
      stopped: !!input.oldClose, jobError: input.jobError, inProgress: !!input.inProgress, guestSignal: input.guestSignal, locked: !!input.locked,
      records: input.oldKick ? [{ id: opsOldMatchId, targetId: opsMatchId, targetUserId: opsGuestId, action: "KICK_PLAYER",
        reason: "Historical kick", adminUserId: opsPlayerId, createdAtUtc: opsTime, hostExecutedAtUtc: input.confirmed ? opsTime : null }] : [],
      writes: [], grants: [], reports: input.reports,
      userMatrix: !!input.userMatrix, username: input.username, balance: 100, creditReceipts: {}, loseCreditResponse: !!input.loseCreditResponse, ownsItem: false,
      duplicateRooms: !!input.duplicateRooms, salvage: !!input.salvage, profileIssues: !!input.profileIssues, dashboardUnavailable: !!input.dashboardUnavailable,
      expiredMatch: !!input.expiredMatch, expiredRoom: !!input.expiredRoom, legacyMetadata: !!input.legacyMetadata,
      paymentsUnavailable: !!input.paymentsUnavailable, adaptiveEvidence: !!input.adaptiveEvidence };
    data = ops;
  } else if (path === "/__configuration") {
    if (request.method === "POST") {
      ops = null;
      includeUnityDefaults = input.balanceDefaults === true;
      fixedWebEnabled = !input.webOff;
      fixedChanges = [];
      for (const config of fixedConfigs) config.isActive = config.hasBeenActivated;
    }
    data = fixedChanges;
  } else if (admin && path === "/api/admin/match-content") {
    data = { entries: [{ map: "SciFi", mode: "EXPEDITION" }, { map: "Scene_A", mode: "EXPEDITION" },
      { map: "Scene_B", mode: "PURGE" }], difficulties: ["EASY", "NORMAL", "HARD"], gameVersions: ["0.1.1", "0.1.2"] };
  } else if (admin && path === "/api/admin/remote-fixed/status") {
    data = { remoteFixedEnabled: fixedWebEnabled, protocolVersion: "RFB-1", supportedMaps: ["SciFi", "Scene_A", "Scene_B"] };
  } else if (admin && path === "/api/admin/remote-fixed/versions") {
    const map = url.searchParams.get("mapId");
    const difficulty = url.searchParams.get("difficulty");
    data = paged(fixedVersions().filter(config => (map ? config.mapId === map : config.mapId !== "Salvage_SciFi")
      && (!difficulty || config.difficulty === difficulty)
      && (!config.isArchived || url.searchParams.get("includeArchived") === "true")
      && (url.searchParams.get("activeOnly") !== "true" || config.isActive)));
  } else if (admin && path.startsWith("/api/admin/remote-fixed/versions/")) {
    const [, , , , , version, action] = path.split("/");
    const config = fixedVersions().find(entry => entry.version === version);
    const activeVersion = fixedConfigs.find(entry => entry.mapId === config?.mapId && entry.isActive)?.version ?? null;
    if (!config) status = 404;
    else if (request.method === "POST" && action === "deactivate") {
      if (!input.reason?.trim()) status = 400;
      else if (!config.isActive || input.expectedActiveVersion !== activeVersion) status = 409;
      else {
        fixedChanges.push({ version, reason: input.reason });
        config.isActive = false;
        data = { previousActiveVersion: version, activeVersion: null, changed: true };
      }
    } else data = { ...config, activeVersion, snapshotJson: JSON.stringify(config.mapId === "Salvage_SciFi" ? salvageRules
      : { schemaVersion: "RFB-2", content: { gameVersion: "0.1.1" },
        stalker: { patrolSpeed: 7, chaseSpeed: 9 } }) };
  } else if (admin && path === "/api/admin/remote-fixed/game-defaults") {
    data = includeUnityDefaults ? { available: true, gameVersion: "0.1.1", profiles: [
      { mapId: "SciFi", difficulty: "NORMAL", patrolSpeed: 6.5, chaseSpeed: 9, detectionSeconds: 2, searchSeconds: 9,
        hearingMultiplier: 1, specialCooldownSeconds: 12, zone1Minions: 1, zone2Minions: 2, zone3Minions: 3, toolsPerZone: 1, revivesPerZone: 1 },
    ] } : { available: false };
  } else if (admin && path === "/api/admin/salvage/default-rules") {
    data = salvageRules;
  } else if (admin && path === "/api/admin/remote-fixed/gameplay-fields") {
    data = includeUnityDefaults ? [{ key: "stalkerDetectSeconds", label: "Thời gian phát hiện (giây)",
      group: "Stalker", min: 0.25, max: 8, integral: false, map: null }] : [];
  } else if (admin && path === "/api/admin/remote-fixed/history") {
    data = paged([]);
  } else if (admin && path === "/api/admin/ai-profile" && request.method === "GET") {
    data = { version: "fixture-ai-v1", publishedAtUtc: opsTime, allowedNoiseTypes: ["SPRINT"],
      settings: { survivalAlpha: .2, noiseAlpha: .2, objectiveAlpha: .2, toolUsageAlpha: .2,
        noiseMin: 0, noiseMax: 100, toolUsageMax: 15, noiseTypes: ["SPRINT"], objectiveTimeMin: 30,
        objectiveTimeMax: 900, historyMatches: 5, historyOpportunities: 20, historyMaxAgeDays: 30, historyHalfLifeDays: 7 } };
  } else if (admin && path === "/api/admin/balance-analytics") {
    const observedAtUtc = "2026-12-08T17:01:00Z";
    const fromUtc = new Date(Date.parse(observedAtUtc) - Number(url.searchParams.get("days") || 30) * 86400000).toISOString();
    data = { fromUtc, observedAtUtc, testOnly: url.searchParams.get("testOnly") === "true", total: 2, limit: 1000, truncated: false, qualification: "INSUFFICIENT_SAMPLE", fixedMatches: 1, adaptiveMatches: 1,
      cohorts: [{ group: "FIXED", matches: 1, wins: 1, averageSeconds: 600, players: 2, survivors: 2, recentMatchIds: [opsMatchId] },
        { group: "ADAPTIVE_HOLD", matches: 1, wins: 0, averageSeconds: 800, players: 2, survivors: 0, recentMatchIds: [] }],
      reasons: [{ reason: "HOLD_SAFE_WINDOW_CLOSED", matches: 1 }], approved: 0, applied: 0, clientObserved: 0, failedEffect: 0 };
  } else if (admin && path === "/api/admin/chat-words" && request.method === "GET") {
    data = { words: ["mục cũ", "giữ nguyên"], updatedAtUtc: null };
  } else if (admin && path === "/api/admin/adaptive" && request.method === "GET") {
    data = { compatibility: "0.1.1", compatibilities: ["0.1.1"], version: "qa-aed", publishedAtUtc: opsTime,
      configuration: adaptiveConfig, catalog: {}, options: [
        { id: "fixed", version: "1", source: "Fixed", isFixedFallback: true, chaseSpeed: 7.5, supportItemBudget: 5 },
        { id: "relief", version: "1", source: "Adaptive", fallbackConfigId: "fixed", fallbackConfigVersion: "1", chaseSpeed: 7.5, supportItemBudget: 6 },
        { id: "increase", version: "1", source: "Adaptive", fallbackConfigId: "fixed", fallbackConfigVersion: "1", chaseSpeed: 8, supportItemBudget: 5 },
      ],
      chaseSpeedAdminVerified: false, pilotEnabled: true, safety: {},
      history: [{ version: "qa-aed", revision: 2, publishedAtUtc: opsTime }] };
  } else if (path === "/__reconciliation") {
    if (request.method === "POST") reconciliation = { fulfilled: input.fulfilled, verified: input.verified !== false, includeZero: input.includeZero === true, changedPack: input.changedPack === true, inventoryRenewed: input.inventoryRenewed === true, retries: 0, searches: {} };
    data = reconciliation;
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/users/" + opsPlayerId) {
    data = { ...transactionAccount, role: "PLAYER", status: "ACTIVE", walletBalance: 60, createdAtUtc: opsTime };
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/users/" + opsPlayerId + "/inventory") {
    const holding = (itemId, itemName, category, source, extra) =>
      ({ itemId, itemName, category, source, acquiredAtUtc: opsTime, isUsable: true, ...extra });
    data = { holdings: [
      holding(itemId, "Field Scanner", "TEAM_TOOL", "ADMIN_GRANT"),
      holding("12000000-0000-0000-0000-000000000002", "Noise Maker", "TEAM_TOOL", "PURCHASE",
        { pricePaid: 0, expiresAtUtc: "2030-12-08T10:00:00Z" }),
      holding("paid-skin", "Ghost Companion", "PET_SKIN", "PAYMENT", {
        inventoryItemId: paidHoldingId, paymentOrderId: itemPaymentId, paymentAmount: 20000, paymentCurrency: "VND",
      }),
      holding(outfitId, "Limited Coat", "CHARACTER_OUTFIT", "PURCHASE", reconciliation.inventoryRenewed
        ? { pricePaid: 75, isUsable: true, walletTransactionId: "later-transaction" }
        : { pricePaid: 50, isUsable: false, walletTransactionId: purchaseReceiptId, expiresAtUtc: "2026-12-09T10:00:00Z" }),
    ], catalog: [], history: [] };
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/payments/" + itemPaymentId) {
    data = { order: { ...paymentOrder(), paymentOrderId: itemPaymentId, purpose: "INVENTORY_ITEM", productReference: "PAID_SKIN",
      amount: 20000, status: "FULFILLED" }, checkout: null, providerEvents: [],
      fulfillment: { kind: "INVENTORY_ITEM", inventoryItemId: paidHoldingId, completedAtUtc: opsTime }, walletTransaction: null };
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/payments/" + orderId + "/retry-fulfillment") {
    reconciliation.retries++;
    if (reconciliation.retries === 1) status = 503;
    else { reconciliation.fulfilled = true; data = { paymentOrderId: orderId }; }
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/payments/" + orderId) {
    data = { order: paymentOrder(), checkout: null,
      providerEvents: [{ paymentProviderEventId: "fixture-event", providerEventId: "provider-event-fixture", provider: "PAYOS",
        normalizedStatus: "PAID", verificationStatus: reconciliation.verified ? "VERIFIED" : "UNVERIFIED", processingOutcome: "FULFILLMENT_PENDING",
        amount: 15000, currency: "VND", receivedAtUtc: opsTime }],
      fulfillment: reconciliation.fulfilled ? { kind: "WALLET_CREDIT", walletTransactionId: creditId, completedAtUtc: opsTime } : null,
      walletTransaction: reconciliation.fulfilled ? creditRow : null };
  } else if (reconciliationAdmin && reconciliation && path === "/api/admin/wallet-transactions/" + creditId) {
    data = { entry: { ...creditRow, id: creditId, referenceId: orderId, purchase: null }, payment: paymentOrder() };
  } else if ((admin || reconciliationAdmin) && purchases.some(row => path === "/api/admin/wallet-transactions/" + row.walletTransactionId)) {
    const row = purchases.find(row => path.endsWith(row.walletTransactionId));
    data = { entry: { id: row.walletTransactionId, userId: row.userId, type: "PURCHASE", amount: -row.priceAtPurchase,
      balanceBefore: 110, balanceAfter: 110 - row.priceAtPurchase,
      referenceId: row.purchaseId, createdAtUtc: row.createdAtUtc, purchase: { ...row, itemName: row.shopItemName } } };
  } else if ((admin && ops && path === "/api/admin/purchases") ||
      (reconciliationAdmin && reconciliation && ["/api/admin/payments", "/api/admin/wallet-transactions", "/api/admin/purchases"].includes(path))) {
    if (reconciliationAdmin) reconciliation.searches[path] = Object.fromEntries(url.searchParams);
    const filters = url.searchParams;
    const exact = (key, value) => !filters.has(key) || filters.get(key) === value;
    const range = (min, max, value, convert = Number) =>
      (!filters.has(min) || value >= convert(filters.get(min))) && (!filters.has(max) || value <= convert(filters.get(max)));
    const includes = (key, value) => !filters.has(key) || value.toLowerCase().includes(filters.get(key).toLowerCase());
    const rows = path.endsWith("/payments")
      ? [paymentOrder()].filter(row => exact("paymentOrderId", row.paymentOrderId) && exact("provider", row.provider)
        && exact("providerTransactionId", row.providerTransactionId) && exact("productReference", row.productReference)
        && exact("status", row.status) && range("minAmount", "maxAmount", row.amount))
      : path.endsWith("/purchases")
        ? purchases.filter(row => exact("shopItemId", row.shopItemId) && exact("category", row.category)
          && includes("itemName", row.shopItemName) && range("minPrice", "maxPrice", row.priceAtPurchase))
        : [creditRow, ...(reconciliation.includeZero ? [{ ...creditRow, transactionId: "zero-fixture", type: "MATCH_REWARD",
          amount: 0, balanceBefore: 110, balanceAfter: 110, description: "" }] : [])].filter(row =>
          exact("direction", row.amount > 0 ? "credit" : row.amount < 0 ? "debit" : "unchanged")
          && exact("type", row.type) && exact("reference", row.reference)
          && range("minAmount", "maxAmount", row.amount) && range("minBalance", "maxBalance", row.balanceAfter));
    const items = rows.filter(row => exact("userId", row.userId) &&
      (includes("username", row.username) || includes("username", row.displayName)) &&
      range("fromUtc", "toUtc", Date.parse(filters.get("dateBy") === "paid" ? row.paidAtUtc : row.createdAtUtc), Date.parse));
    data = { ...paged(items), page: Number(url.searchParams.get("page") || 1), totalPages: 2 };
  } else if (admin && ops && path === "/api/admin/dashboard") {
    if (ops.dashboardUnavailable) status = 503;
    else data = { observedAtUtc: opsTime, onlinePlayersEstimate: 1, activeRooms: opsRoomActive() ? 1 : 0,
      activeMatches: ops.inProgress && opsMatchActive() ? 1 : 0, registeredPlayers: 1, recentRooms: [opsRoom()],
      activity: { fromUtc: "2026-11-09T17:00:00Z", players: 1, started: 2, withResult: 0, missingResult: 1, inProgress: 0, expired: 1, unclassified: 0 },
      profileProcessing: { pending: 0, processing: ops.profileIssues ? 1 : 0,
        failed: ops.profileIssues ? 1 : 0, expiredLeases: ops.profileIssues ? 1 : 0 } };
  } else if (admin && ops && path === "/api/admin/profile-jobs") {
    const filters = url.searchParams;
    const byStatus = opsProfileJobs().filter(job => !filters.has("status") || job.status.toLowerCase() === filters.get("status"));
    const reasonKey = error => error === "DbUpdateException" ? "other" : error;
    const items = byStatus.filter(job => (!filters.has("reason") || reasonKey(job.lastError) === filters.get("reason"))
      && (!filters.has("minAttempts") || job.attempts >= Number(filters.get("minAttempts"))));
    data = { ...paged(items), totalItems: items.length, reasons: [...new Set(byStatus.map(job => reasonKey(job.lastError)).filter(Boolean))] };
  } else if (admin && ops && path === "/api/admin/rooms/activity") {
    data = url.searchParams.get("days") === "7" ? {
      from: "2026-12-05", through: "2026-12-11", closedRooms: 2, closedWithoutMatch: 1,
      closuresByReason: [{ reason: "ADMIN", count: 1 }, { reason: "ROOM_LEASE_EXPIRED", count: 1 }],
      regions: [{ region: "asia", rooms: 2, matches: 3 }, { region: null, rooms: 1, matches: 0 }],
    } : {
      from: "2026-11-12", through: "2026-12-11", closedRooms: 8, closedWithoutMatch: 4,
      closuresByReason: [{ reason: "HOST_LEFT", count: 3 }, { reason: "ADMIN", count: 2 },
        { reason: "ROOM_LEASE_EXPIRED", count: 2 }, { reason: "UNKNOWN", count: 1 }],
      regions: [{ region: "asia", rooms: 8, matches: 11 }, { region: "eu", rooms: 1, matches: 2 },
        { region: null, rooms: 1, matches: 0 }],
    };
  } else if (admin && ops && path === "/api/admin/rooms") {
    const code = url.searchParams.get("roomCode")?.toLowerCase();
    data = (ops.duplicateRooms ? [opsRoom(), opsOldRoom()] : [opsRoom()])
      .filter(room => (!code || room.fusionSessionName.includes(code)) && (url.searchParams.get("activeOnly") !== "true" || !room.closedAtUtc && !ops.expiredRoom));
  }
  else if (admin && ops && path === "/api/admin/matches/logs") {
    const filters = url.searchParams;
    ops.matchFilters = Object.fromEntries(filters);
    const match = opsMatch();
    const stale = { ...match, matchId: opsOldMatchId, roomSessionId: opsOldRoomId, status: "InMatch", isLive: false };
    const items = (ops.duplicateRooms ? [match, stale] : [match]).filter(item =>
      (!filters.has("roomCode") || item.fusionSessionName.includes(filters.get("roomCode").toLowerCase())) &&
      (!filters.has("statuses") || filters.get("statuses").split(",").includes(item.status) && (item.status === "Ended" || item.isLive)) &&
      (!filters.has("maps") || filters.get("maps").split(",").includes(item.mapId)) &&
      (!filters.has("roomInstanceId") || filters.get("roomInstanceId") === item.roomSessionId) &&
      (filters.get("liveOnly") !== "true" || item.isLive));
    data = { ...paged(items), totalItems: items.length, page: Number(filters.get("page") ?? "1"),
      totalPages: items.length && !ops.duplicateRooms && filters.get("liveOnly") !== "true" ? 2 : 1 };
  }
  else if (admin && ops && path === "/api/admin/rooms/" + opsRoomId) data = opsRoom();
  else if (admin && ops && path === "/api/admin/rooms/" + opsOldRoomId) data = opsOldRoom();
  else if (admin && ops && path === "/api/admin/matches/" + opsMatchId + "/adaptive")
    data = { baseline: ops.salvage ? { source: "LOCAL", matchPurpose: "PRODUCTION", matchDataPolicy: "TEST_ONLY" } :
      ops.legacyMetadata ? { source: "REMOTE_FIXED", version: "OLD_CONFIGURATION_INTERNAL", matchPurpose: "PRODUCTION", matchDataPolicy: "STANDARD" } : null,
      preMatch: [], decisions: [], teamProfile: ops.objective ? {
        status: "Processed", updatedAtUtc: opsTime, processingRevision: 1, processingReason: "PHASE_REGISTRY_NOT_CONFIGURED",
        objectiveTimeSeconds: null, objectiveTimeStatus: "Invalid",
        objectivePreview: { version: "EXPEDITION_PHASES_V1", seconds: ops.objective === "complete" ? 125 : null,
          status: ops.objective === "complete" ? "Available" : "Unavailable",
          reason: ops.objective === "complete" ? "REQUIRED_COMPONENT_DEFERRED" : "OBJECTIVE_PHASE_PAIR_MISSING" },
      } : null,
      evidence: ops.adaptiveEvidence ? {
        sourceFingerprint: "mau-doi-soat-ai", phaseOrdinal: 1, sourcePlanRevision: 2, sourcePlanFingerprint: "mau-phien-ban-ai",
        pressureComplete: false, pressureStatus: "VERIFIED_PARTIAL", missingChannels: ["ResourceAccess"],
        completeTierStatus: "UNAVAILABLE", players: [{ userId: opsPlayerId, verifiedScore: null, conservativeLowerBound: .24,
          components: [{ channel: "Stalker", value: .24 }], tier: null, tierStatus: "UNAVAILABLE" }],
        runtimePlan: { revision: 2, fingerprint: "mau-ke-hoach-ai", hostApplied: true, behaviorallyVerified: false,
          values: { ChaseSpeed: 7.5, HearingMultiplier: null, SearchSeconds: 0 } },
        support: { ordinaryActions: 0, emergencyActions: 0 },
      } : null,
      reprocessBlock: ops.jobError ? ops.jobError : null,
      profile: ops.profileIssues ? { status: "FAILED", attempts: 20, lastError: ops.jobError ?? "TERMINAL_TELEMETRY_MISSING", nextAttemptAtUtc: opsTime } : null };
  else if (admin && ops && path === "/api/admin/matches/" + opsMatchId) {
    data = { match: opsMatch(), players: [
      { userId: opsPlayerId, username: "host-qa", participated: true, boundAtUtc: opsTime,
        lastRoomSignalAtUtc: opsTime, hasRecentRoomSignal: true },
      { userId: opsGuestId, username: ops.legacyMetadata ? "" : "guest-qa", participated: true, boundAtUtc: opsTime,
        lastRoomSignalAtUtc: ops.guestSignal ? opsTime : null, hasRecentRoomSignal: ops.guestSignal !== "stale",
        disconnectedAtUtc: ops.guestSignal === "left" ? opsTime : null,
        kickedAtUtc: ops.records.some((entry) => entry.targetUserId === opsGuestId) ? opsTime : null },
    ] };
  } else if (admin && ops && path === "/api/admin/users") {
    const filters = url.searchParams;
    const query = (filters.get("search") ?? "").toLowerCase();
    const candidates = ops.userMatrix ? [opsAdmin, opsPlayer(), { ...opsPlayer(), userId: opsGuestId,
      username: "guest-qa", displayName: "Guest QA", status: "ACTIVE", walletBalance: 0,
      hasRecentGameHeartbeat: false, lastGameHeartbeatAtUtc: null, lastSessionActivityAtUtc: null }] : [opsPlayer()];
    const items = candidates.filter(user =>
      (!filters.has("role") || user.role === filters.get("role")) &&
      (!filters.has("status") || user.status === filters.get("status")) &&
      (filters.get("onlineEstimateOnly") !== "true" || user.role === "PLAYER" && user.hasRecentGameHeartbeat) &&
      (user.username.toLowerCase().includes(query) || user.displayName.toLowerCase().includes(query)));
    data = { ...paged(items), totalItems: items.length };
  }
  else if (admin && ops && path === "/api/admin/users/" + opsAdmin.userId) data = opsAdmin;
  else if (admin && ops && path === "/api/admin/users/" + opsPlayerId) data = { ...opsPlayer(), isFlagged: ops.isFlagged };
  else if (admin && ops && path === "/api/admin/users/" + opsPlayerId + "/ai-history") data = { rows: [], profile: null };
  else if (admin && ops && path === "/api/admin/users/" + opsPlayerId + "/inventory") {
    const fixtureItem = { itemId, itemName: "Field Scanner", category: "TEAM_TOOL" };
    if (request.method === "POST") {
      ops.ownsItem = input.grant;
      ops.writes.push({ path, ...input });
    }
    data = { holdings: ops.ownsItem ? [{ ...fixtureItem, source: "ADMIN_GRANT", acquiredAtUtc: opsTime }] : [],
      catalog: [fixtureItem], history: [] };
  }
  else if (admin && ops && ["/api/admin/payments", "/api/admin/wallet-transactions"].includes(path)) {
    if (path.endsWith("/payments") && ops.paymentsUnavailable) {
      response.writeHead(503, { "Content-Type": "application/json" });
      return response.end(JSON.stringify({ success: false, message: "Internal fixture diagnostic" }));
    }
    data = paged([]);
  }
  else if (admin && ops && path === "/api/admin/users/" + opsPlayerId + "/experience") {
    if (request.method === "POST") {
      data = { id: "xp-record", amount: input.amount, levelBefore: 1, levelAfter: 2, reason: input.reason,
        createdAtUtc: opsTime, adminUserId: opsPlayerId };
      ops.grants.unshift(data);
      ops.writes.push({ path, ...input });
    } else data = { profile: { level: 3, experiencePoints: 0, lifetimeExperiencePoints: 0 }, grants: ops.grants };
  } else if (admin && ops && path === "/api/admin/users/" + opsPlayerId + "/wallet/credit" && request.method === "POST") {
    if (!input.requestId) status = 400;
    else if (ops.creditReceipts[input.requestId]) data = ops.creditReceipts[input.requestId];
    else {
      data = { amount: input.amount, balanceBefore: ops.balance, balanceAfter: ops.balance + input.amount, transactionId: "credit-record" };
      ops.balance = data.balanceAfter;
      ops.creditReceipts[input.requestId] = data;
      if (ops.loseCreditResponse) { ops.loseCreditResponse = false; status = 503; }
    }
    ops.writes.push({ path, ...input });
  } else if (admin && ops && path.startsWith("/api/admin/moderation/")) {
    const targetId = path.split("/").at(-1);
    if (request.method === "POST") {
      data = { id: "moderation-record", targetId, action: input.action, adminUserId: opsPlayerId, reason: input.reason, createdAtUtc: opsTime };
      if (input.action === "STOP_MATCH" && targetId === opsMatchId) {
        ops.stopped = true;
        ops.closed = "Trận đấu đã bị quản trị viên dừng.";
        ops.closedAtUtc = new Date().toISOString();
      }
      if (input.action === "LOCK_USER") ops.locked = true;
      if (input.action === "UNLOCK_USER") ops.locked = false;
      ops.records.unshift(data);
      ops.writes.push({ path, ...input });
    } else data = ops.records.filter((record) => record.targetId === targetId);
  } else if (admin && ops && path === "/api/admin/matches/" + opsMatchId + "/players/" + opsGuestId + "/kick" && request.method === "POST") {
    data = { id: input.actionId, targetId: opsMatchId, targetUserId: opsGuestId, action: "KICK_PLAYER",
      reason: input.reason, adminUserId: opsPlayerId, createdAtUtc: opsTime };
    ops.records.unshift(data);
    ops.writes.push({ path, ...input });
  } else if (admin && ops && path === "/api/admin/rooms/" + opsRoomId + "/close" && request.method === "POST") {
    ops.closed = input.reason;
    ops.closedAtUtc = new Date().toISOString();
    ops.writes.push({ path, ...input });
    data = opsRoom();
  } else if (path === "/__commerce" && request.method === "POST") {
    owned = false;
    imageOverride = null;
    requireCommerceConsent = input.requireConsent === true;
    if (requireCommerceConsent) acceptedVersion = null;
    rentalLimit = input.rental ? 2 : null;
    includeCatalogImages = input.catalogImages === true;
    rentalSold = 0;
    rentalExpiry = null;
    toolPrice = item.price;
    toolLevel = 1;
    rewardSettings = { ...rewardDefaults };
    economyAudit = [];
    economyProposals = input.history ? Array.from({ length: 13 }, (_, index) => ({
      id: "proposal-" + index, itemId, previousPrice: 30, proposedPrice: 35,
      previousRequiredLevel: index ? null : 1, proposedRequiredLevel: index ? null : 2,
      reason: "Kiểm tra lịch sử đề xuất cũ", status: index ? "APPROVED" : "PENDING",
      proposedByUserId: economyAdminId, proposedAtUtc: "2026-12-01T00:00:00Z",
    })) : [];
    toolUpdatedAt = "2026-12-01T00:00:00Z";
    limitedSold = false;
    storefrontSale = input.soldOutSale ? { id: batchId, shopItemId: outfitId, state: "SOLD_OUT", quantity: 1, remaining: 0,
      soldCount: 1, startsAtUtc: "2026-12-01T00:00:00Z", endsAtUtc: "2026-12-31T00:00:00Z" } : null;
    adminSaleBatches = storefrontSale ? [storefrontSale] : [];
    eventGift = null;
    eventClaim = null;
    promotion = null;
    promotedPurchase = false;
    announcement = null;
    loadoutRevision = 0;
    teamTools = [];
  } else if ((admin || reconciliationAdmin) && path === "/api/admin/payment-packages/references" && request.method === "GET") {
    data = [reconciliation?.changedPack ? "RECONCILIATION_PACK" : "WALLET_COIN_100", "LEGACY_PACKAGE"];
  } else if (admin && path === "/api/admin/payment-packages" && request.method === "GET") {
    data = initialPackages();
  } else if (path === "/__packages" && request.method === "POST") {
    packages = input.reset ? null : initialPackages();
    data = {};
  } else if (packages && reconciliationAdmin && path === "/api/admin/payment-packages") {
    data = packages;
    if (request.method === "POST") {
      const before = packages.items.find(item => item.productReference === input.productReference);
      if ((before?.revision ?? -1) !== input.expectedRevision) status = 409;
      else {
        const after = { ...input, provider: "PAYOS", currency: "VND", revision: (before?.revision ?? 0) + 1 };
        packages.items = [...packages.items.filter(item => item !== before), after];
        packages.history.unshift({ admin: "Admin", changedAtUtc: opsTime, before, after });
        data = after;
      }
    }
  } else if (packages && path === "/api/payments/catalog") {
    data = { items: packages.items.filter(item => item.isActive) };
  } else if (path === "/api/payments/catalog") {
    data = { items: reconciliation?.changedPack
      ? [...portalProducts, { ...portalProducts[0], productReference: "RECONCILIATION_PACK", walletCredit: 400 }]
      : portalProducts };
  } else if (path === "/api/auth/login" && input.username === "portal-player") {
    const claims = Buffer.from(JSON.stringify({ sub: "portal-fixture", unique_name: "Portal QA", role: "PLAYER",
      exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
    data = { accessToken: ["fixture", claims, "fixture"].join("."), expiresAt: new Date(Date.now() + 3600000).toISOString(),
      user: { role: "PLAYER" } };
  } else if ((portalPlayer || portalProfileMode === "sync") && path === "/api/player/me") {
    const synced = portalProfileMode === "sync" && ops;
    if (synced) ops.profileReads = (ops.profileReads ?? 0) + 1;
    data = { userId: opsPlayerId, displayName: "Người chơi QA", walletBalance: synced ? ops.balance : 275, totalMatches: 9, totalWins: 4,
      level: synced ? ops.grants[0]?.levelAfter ?? 1 : portalProfileMode === "cap" ? 12 : 3, experiencePoints: 420, lifetimeExperiencePoints: 670,
      ...(portalProfileMode === "missing" ? {} : { levelCap: 12, experienceInLevel: 80, experienceRequiredForNextLevel: 200 }),
      levelUnlocks: [
        { itemId: "level-old", itemName: "Vật phẩm mốc cũ", requiredLevel: 2, owned: true, experienceRemaining: 0 },
        { itemId: "level-next", itemName: "Vật phẩm mốc kế tiếp", requiredLevel: 4, owned: false, experienceRemaining: 120 },
      ],
      cosmeticRewards: portalRewards, recentMatch: { mapId: "SciFi", endedAtUtc: opsTime, outcome: "WIN" } };
  } else if (portalPlayer && path === "/api/player/me/avatar") {
    data = { pixels: "" };
  } else if (portalPlayer && path === "/api/player/cosmetics/reconcile") {
    data = portalRewards;
  } else if (portalPlayer && path === "/api/payments/orders") {
    const orders = portalProfileMode === "statuses" ? ["PAID", "PENDING_PAYMENT", "FULFILLED", "FAILED", "CREATED", "NEW_VALUE"]
      .map((status, index) => ({ ...portalOrder, status, paymentOrderId: portalOrderId.slice(0, -2) + String(index).padStart(2, "0") }))
      : [portalOrder];
    data = { ...paged(orders), page: Number(url.searchParams.get("page") || 1), totalPages: 2 };
  } else if (portalPlayer && path === "/api/payments/orders/" + portalOrderId) {
    data = portalOrder;
  } else if (portalPlayer && path === "/api/shop/purchases") {
    data = { ...paged([{ purchaseId, itemName: "Field Scanner", category: "TEAM_TOOL", pricePaid: 50,
      status: "COMPLETED", purchasedAtUtc: opsTime, expiresAtUtc: "2026-12-09T10:00:00Z" }]),
      page: Number(url.searchParams.get("page") || 1), totalPages: 2 };
  } else if (portalPlayer && path === "/api/player/me/wallet/transactions") {
    portalWalletFilter = Object.fromEntries(url.searchParams);
    data = { ...paged([portalEntry]),
      reconciliation: { opening: 200, openingSource: "FIRST_TRANSACTION", net: 75, current: 275, difference: 0 },
      page: Number(url.searchParams.get("page") || 1), totalPages: 2 };
  } else if (portalPlayer && path === "/api/player/me/wallet/transactions/" + portalLedgerId) {
    data = { entry: portalEntry };
  } else if (path === "/api/auth/login" && input.username === "receipt-player") {
    const claims = Buffer.from(JSON.stringify({ sub: "commerce-fixture", unique_name: "Player", role: "PLAYER",
      exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
    data = { accessToken: ["fixture", claims, "fixture"].join("."), expiresAt: new Date(Date.now() + 3600000).toISOString(),
      user: { role: "PLAYER" } };
  } else if (path === "/__fixture") {
    if (request.method === "POST") {
      acceptedVersion = input.acceptance ?? null;
      if (!input.version) submissions = [];
      version = input.version ?? bundle.bundleVersion;
    }
    data = { submissions };
  } else if (path === "/api/agreements/documents") {
    const documents = bundle.documents.map((document, index) =>
      version === "renewed-version" && index === 0 ? { ...document, titleVi: "Renewed agreement fixture" } : document);
    data = { bundle: { ...bundle, bundleVersion: version, documents }, contentSha256: hash() };
  }
  else if (path === "/api/agreements/status") data = { accepted: portalPlayer || (commerce && !requireCommerceConsent) || acceptedVersion === version, bundleVersion: version, contentSha256: hash() };
  else if (path === "/api/agreements/accept") {
    if (input.bundleVersion !== version || input.contentSha256 !== hash()) status = 409;
    else if (!["adultConfirmed", "warningAcknowledged", "termsAccepted", "privacyNoticeAcknowledged", "communityAccepted", "transactionsAccepted"].every(key => input[key] === true)) status = 400;
    else { acceptedVersion = version; data = { accepted: true }; }
    submissions.push({ bundleVersion: input.bundleVersion, status });
  } else if (admin && path === "/api/admin/game-activity/matches") data = {
    observedAtUtc: "2026-12-11T10:00:00Z", from: "2026-11-12", through: "2026-12-11", connectionCoverageFrom: null,
    results: url.searchParams.get("map") === "Salvage_SciFi" ? [] : [
      { mapId: "SciFi", difficulty: "NORMAL", results: 2, wins: 1, averageSeconds: 900, averageWinSeconds: 1200, averageLossSeconds: 600,
        endedParticipants: 6, survivors: 4, objectiveCompletion: null },
      { mapId: "Scene_B", difficulty: "EASY", results: 1, wins: 1, averageSeconds: 700, averageWinSeconds: 700, averageLossSeconds: null,
        endedParticipants: 2, survivors: 2, objectiveCompletion: null },
    ],
    participation: url.searchParams.has("map") ? null : {
      players: 4, participations: 8, singleMatchPlayers: 1,
      teamSizes: [{ players: 2, matches: 2 }, { players: 4, matches: 1 }],
    },
    connections: url.searchParams.has("map") ? [] : [
      { kind: "PlayerDisconnected", events: 4, matches: 2 },
      { kind: "PlayerReconnected", events: 3, matches: 2 },
    ],
    gameplay: url.searchParams.has("map") ? [] : [
      { mapId: "SciFi", difficulty: "NORMAL", participations: 6, detections: 3, downed: 2, revived: 1,
        contribution: 0, objectiveActions: 2, rescueActions: null },
      { mapId: "Scene_B", difficulty: "EASY", participations: 2, detections: 0, downed: 0, revived: 0,
        contribution: 0, objectiveActions: 1, rescueActions: 0 },
    ],
    timings: url.searchParams.has("map") ? [] : [
      { kind: "Loading", attempts: 5, succeeded: 3, failed: 1, cancelled: 1, pending: 0,
        successfulPlayers: 3, successfulAverageMilliseconds: 4500 },
      { kind: "Reconnect", attempts: 1, succeeded: 0, failed: 0, cancelled: 0, pending: 1,
        successfulPlayers: 0, successfulAverageMilliseconds: null },
    ],
    activity: url.searchParams.get("map") === "Salvage_SciFi"
      ? { allMapStarts: 6, players: 0, singleStartPlayers: 0, secondMatchPlayers: 0, maps: [], startsByModeAndDifficulty: [],
        startsByDay: [], startsByMapAndDifficulty: [] }
      : { allMapStarts: 6, players: 4, singleStartPlayers: 2, secondMatchPlayers: 1,
        maps: [{ mapId: "SciFi", started: 3, players: 4, ended: 3, withResult: 2 },
          { mapId: "Scene_B", started: 2, players: 3, ended: 1, withResult: 1 },
          { mapId: "Scene_A", started: 1, players: 1, ended: 0, withResult: 0 }],
        startsByModeAndDifficulty: [{ mode: "EXPEDITION", difficulty: "NORMAL", started: 3 },
          { mode: "EXPEDITION", difficulty: "HARD", started: 1 }, { mode: "PURGE", difficulty: "EASY", started: 2 }],
        startsByDay: [{ day: "2026-11-30", started: 2 }, { day: "2026-12-01", started: 1 },
          { day: "2026-12-06", started: 1 }, { day: "2026-12-07", started: 2 }],
        startsByMapAndDifficulty: [{ mapId: "SciFi", difficulty: "NORMAL", started: 2, difficultyTotal: 3 },
          { mapId: "Scene_A", difficulty: "NORMAL", started: 1, difficultyTotal: 3 },
          { mapId: "SciFi", difficulty: "HARD", started: 1, difficultyTotal: 1 },
          { mapId: "Scene_B", difficulty: "EASY", started: 2, difficultyTotal: 2 }] },
    disconnections: { events: 4, players: 2, participantsWithDuration: 0, observedMilliseconds: 0,
      observedParticipations: url.searchParams.get("map") === "Salvage_SciFi" ? 0 : 8,
      disconnectedParticipations: url.searchParams.get("map") === "Salvage_SciFi" ? 0 : 2 },
    departuresByMap: [{ mapId: "SciFi", voluntary: 2, notReconnected: 1, removed: 0, unclear: 1, pendingRemoval: 1, afterFailedReconnect: 1 }],
    departuresByMode: [{ key: "EXPEDITION", voluntary: 2, notReconnected: 1, removed: 0, unclear: 1, pendingRemoval: 1, afterFailedReconnect: 1 }],
    departuresByDifficulty: [{ key: "NORMAL", voluntary: 2, notReconnected: 1, removed: 0, unclear: 1, pendingRemoval: 1, afterFailedReconnect: 1 }],
    replayByMap: [{ mapId: "SciFi", observed: 4, playedAgain: 3, knownNextMap: 3, sameMap: 1,
      knownNextMode: 3, sameMode: 2, medianSecondsToNext: 720, averageSecondsToNext: 780 }],
    replayAfterMatch: [
      { outcome: "WIN", observed: 3, playedAgain: 2, observedPlayers: 3, returningPlayers: 2 },
      { outcome: "LOSE", observed: 2, playedAgain: 1, observedPlayers: 2, returningPlayers: 1 },
      { outcome: "LEFT", observed: 2, playedAgain: 1, observedPlayers: 2, returningPlayers: 1 },
      { outcome: "DISCONNECTED", observed: 1, playedAgain: 1, observedPlayers: 1, returningPlayers: 1 },
    ],
    reconnectByMapAndDifficulty: url.searchParams.get("map") === "Salvage_SciFi" ? [] : [
      { mapId: "SciFi", difficulty: "NORMAL", succeeded: 3, failed: 1, cancelled: 1, pending: 1,
        durationSamples: 3, p50Milliseconds: 2400, p95Milliseconds: 10000 },
      { mapId: "SciFi", difficulty: "HARD", succeeded: 0, failed: 1, cancelled: 0, pending: 0,
        durationSamples: 0, p50Milliseconds: null, p95Milliseconds: null },
    ],
    afterLeaving: { observedPlayers: 2, playersWithoutReturn: 1 },
    departureRate: url.searchParams.get("map") === "Salvage_SciFi"
      ? { classifiedParticipations: 0, confirmedDepartures: 0, confirmedPlayers: 0, unclearWithResult: 1 }
      : { classifiedParticipations: 5, confirmedDepartures: 2, confirmedPlayers: 2, unclearWithResult: 1 },
    hostHandoff: url.searchParams.get("map") === "Salvage_SciFi"
      ? { confirmedOnly: 0, reportedErrorOnly: 0, confirmedAndReportedError: 0 }
      : { confirmedOnly: 2, reportedErrorOnly: 1, confirmedAndReportedError: 1 },
  };
  else if (admin && ops && path === "/api/admin/economy/items" && request.method === "POST") {
    ops.listing = { ...template, itemName: input.listing.itemName, description: input.listing.description, price: input.price,
      isActive: input.isActive, requiredLevel: 3, updatedAtUtc: opsTime };
    data = { itemId: template.itemId };
  } else if (admin && ops?.listing && path === "/api/admin/economy/items/" + template.itemId + "/details") {
    Object.assign(ops.listing, { itemName: input.listing.itemName, description: input.listing.description });
    data = { itemId: template.itemId };
  } else if (admin && ops?.listing && path === "/api/admin/economy/items/" + template.itemId + "/availability") {
    ops.listing.isActive = input.isActive;
    data = { itemId: template.itemId };
  }
  else if (admin && path === "/api/admin/economy") data = {
    availableItems: ops?.listing ? [] : [template],
    items: [...(ops?.listing ? [ops.listing] : []), { itemId: outfitId, itemName: "Limited Coat", category: "CHARACTER_OUTFIT", price: 50, requiredLevel: 1,
      isActive: true, updatedAtUtc: "2026-12-01T00:00:00Z" },
      { ...item, itemName: item.name, price: toolPrice, requiredLevel: toolLevel, isActive: true, updatedAtUtc: toolUpdatedAt, dailyRentalLimit: rentalLimit },
      ...(includeCatalogImages ? [
        { itemId: "12000000-0000-0000-0000-000000000004", itemName: "Door Jammer", category: "TEAM_TOOL", price: 275, requiredLevel: 1, isActive: true },
        { itemId: "12000000-0000-0000-0000-000000000006", itemName: "Core Stabilizer", category: "TEAM_TOOL", price: 350, requiredLevel: 4, isActive: true },
        { itemId: "13000000-0000-0000-0000-000000000002", itemName: "Cursed Priest", category: "CHARACTER", price: 900, requiredLevel: 6, isActive: true },
      ] : [])],
    itemUsage: url.searchParams.get("itemUsage") === "true" ? { [itemId]: { holders: 3, equipped: 2 } } : null,
    toolRentalSoldToday: { [itemId]: rentalSold },
    toolRentalCountLast30Days: { [itemId]: rentalSold + 3 },
    toolRentalStatsLast30Days: { [itemId]: { creditsSpent: 95, observed: 2, repeated: 1 } },
    walletTelemetry: {
      days: 30, players: 1, walletP50: 200, walletP90: 200,
      experienceSources: { gameplay: 100, admin: 0, adminGrants: 0 },
      flows: [{ source: "MATCH_REWARD", credits: 120, transactions: 3 }, { source: "PURCHASE", credits: -60, transactions: 2 }],
      purchasesByCategory: [{ category: "TEAM_TOOL", creditsSpent: 60, purchases: 2 }],
      cohorts: [{ matchesInWindow: "3–5", players: 1, walletP50: 200, walletP90: 200, gameplayCredits: 120, purchases: 2 }],
      unlocks: [{ itemName: "Field Scanner", requiredLevel: 3, price: 60, priceWasSnapshotted: false,
        walletAtUnlock: 120, affordabilityRatio: 2, historyComplete: false, userId: opsPlayerId, itemId, unlockedAtUtc: opsTime }],
    },
    rewardAudit: url.searchParams.get("rewardAudit") === "true" ? {
      days: 30, complete: 4, pending: 1, missing: 1, experience: 200, xpSamples: 4,
      progression: {
        experienceTotals: { gameplay: 12345, admin: 456 },
        milestones: [{ level: 3, players: 2, matchPlayers: 1, adminPlayers: 2 }],
        cosmetics: [{ rewardKey: "level15_badge", name: "Dấu ấn thám hiểm", received: 2, inPeriod: 1 }],
      },
      missingMatches: [{ matchId: opsMatchId, mapId: "SciFi", difficulty: "NORMAL", endedAtUtc: opsTime, expected: 2, received: 1 }],
      groups: [
        { mapId: "SciFi", mode: "EXPEDITION", difficulty: "NORMAL", credits: 100, receipts: 3, experience: 40, xpSamples: 2 },
        { mapId: "Scene_B", mode: "PURGE", difficulty: "HARD", credits: 50, receipts: 2, experience: 160, xpSamples: 2 },
        { mapId: "Salvage_SciFi", mode: "SALVAGE", difficulty: "EASY", credits: 120, receipts: 1, experience: 0, xpSamples: 0 },
      ],
    } : null,
    rewardTelemetry: { days: 30, limit: 2000, truncated: false, cohorts: [
        { mapId: "SciFi", difficulty: "NORMAL", playerCount: 2, rewardPolicyVersion: "REWARD_V3",
          matches: 4, eligibleWins: 0, medianWinMinutes: null, suggestedReferenceMinutes: null, creditsPerPlayerHour: 0, xpPerPlayerHour: 0 },
        { mapId: "Salvage_SciFi", difficulty: "NORMAL", playerCount: 1, rewardPolicyVersion: "SALVAGE_DAILY_V2",
          matches: 50, eligibleWins: 50, medianWinMinutes: 18, suggestedReferenceMinutes: 18, creditsPerPlayerHour: 45, xpPerPlayerHour: 60 },
      ],
      normalExpeditionWinCreditsMedian: 25, normalExpeditionWinGrants: 10 },
    saleBatches: adminSaleBatches.map(batch => ({ purchases: 0, creditsCollected: 0, ...batch })), proposals: economyProposals, rewards: rewardSettings, rewardPolicy: rewardSettings.policyKey, maximumCurrencyPerMatch: rewardSettings.maximum,
  };
  else if (admin && path === "/api/admin/users/" + economyAdminId) {
    data = { userId: economyAdminId, username: "economy-admin", displayName: "Quản trị QA" };
  }
  else if (admin && path === "/api/admin/economy/history") {
    const action = url.searchParams.get("action");
    const entries = economyAudit.filter(entry => !action || entry.action === action);
    const pageSize = 20;
    const totalPages = Math.ceil(entries.length / pageSize);
    const page = Math.max(1, Math.min(Number(url.searchParams.get("page")) || 1, totalPages));
    data = { items: entries.slice((page - 1) * pageSize, page * pageSize), page, totalPages, totalItems: entries.length };
  }
  else if (admin && path === "/api/admin/economy/rewards/preview" && request.method === "POST") {
    // Fixed response fixtures. Policy math and database parity are tested in .NET.
    if (input.outcome !== "LOSE" || input.participationSeconds !== 120 || input.settings?.policyKey !== "REWARD_V3") status = 400;
    else data = { policyKey: "REWARD_V3", eligibility: "ELIGIBLE_V1", multiplier: 1, creditedMinutes: 2,
      credits: input.settings.v3LossCreditsPerMinute === 5 ? 10 : 8, experience: 4 };
  }
  else if (admin && path === "/api/admin/economy/rewards" && request.method === "POST") {
    if (input.effectiveAtUtc !== rewardSettings.effectiveAtUtc || !["REWARD_V1", "REWARD_V2", "REWARD_V3"].includes(input.policyKey)
      || input.maximum !== 320 || input.win !== 150 || input.winExperience !== 75) status = 400;
    else {
      const before = rewardSettings;
      const { auditReason, ...saved } = input;
      const version = economyAudit.filter(entry => entry.action === "REWARD_SAVE").length + 1;
      rewardSettings = data = { ...saved, effectiveAtUtc: "2026-12-09T06:30:00." + String(version).padStart(6, "0") + "Z" };
      auditEconomy("REWARD_SAVE", "reward-shared", null, auditReason, before, data);
    }
  }
  else if (admin && path === "/api/admin/economy/prices/apply" && request.method === "POST") {
    if (input.itemId !== itemId || input.expectedPrice !== toolPrice || input.expectedRequiredLevel !== toolLevel || input.reason?.length < 10) status = 409;
    else {
      data = { id: "price-" + economyProposals.length, itemId, previousPrice: toolPrice, proposedPrice: input.price,
        previousRequiredLevel: toolLevel, proposedRequiredLevel: input.requiredLevel, status: "APPROVED", reason: input.reason,
        proposedByUserId: economyAdminId, reviewedByUserId: economyAdminId, proposedAtUtc: "2026-12-09T06:31:00Z", reviewedAtUtc: "2026-12-09T06:31:00Z" };
      toolPrice = input.price;
      toolLevel = input.requiredLevel;
      economyProposals.unshift(data);
    }
  }
  else if (admin && path === "/api/admin/economy/prices/proposal-0/review" && request.method === "POST") {
    const proposal = economyProposals.find(entry => entry.id === "proposal-0");
    if (proposal?.status !== "PENDING" || !input.reason || typeof input.approve !== "boolean") status = 409;
    else {
      Object.assign(proposal, { status: input.approve ? "APPROVED" : "REJECTED", reviewReason: input.reason,
        reviewedByUserId: economyAdminId, reviewedAtUtc: "2026-12-09T06:32:00Z" });
      data = proposal;
    }
  }
  else if (admin && path.match(/^\/api\/admin\/economy\/sale-batches\/[^/]+\/end$/) && request.method === "POST") {
    const id = path.split("/").at(-2);
    const batch = adminSaleBatches.find((entry) => entry.id === id);
    if (!batch) status = 404;
    else {
      const before = { ...batch };
      Object.assign(batch, { returnToRegularSale: input.returnToRegularSale, state: "ENDED", endedEarlyAtUtc: new Date().toISOString() });
      auditEconomy("SHOP_SALE_BATCH_END", batch.id, "Limited Coat", input.auditReason, before, { ...batch });
      data = batch;
    }
  }
  else if (admin && path === "/api/admin/economy/tool-rentals" && request.method === "POST") {
    if (input.itemId !== itemId || input.price !== 25 || ![0, 20].includes(input.dailyLimit) || input.expectedUpdatedAtUtc !== toolUpdatedAt) {
      status = 400;
      errorCode = "VALIDATION_ERROR";
    } else {
      toolPrice = input.price;
      rentalLimit = input.dailyLimit;
      toolUpdatedAt = "2026-12-01T00:01:00Z";
      data = { itemId, price: toolPrice, dailyLimit: rentalLimit };
    }
  }
  else if (admin && path === "/api/admin/economy/sale-batches" && request.method === "POST") {
    if (input.itemId !== outfitId || input.quantity !== 2 || input.startsAtUtc !== "2026-12-20T11:00:00.000Z" ||
      input.endsAtUtc !== "2026-12-20T14:00:00.000Z") {
      status = 400;
      errorCode = "VALIDATION_ERROR";
    } else {
      data = { id: batchId, shopItemId: outfitId, quantity: input.quantity, soldCount: 0, state: "UPCOMING",
        startsAtUtc: input.startsAtUtc, endsAtUtc: input.endsAtUtc, returnToRegularSale: input.returnToRegularSale };
      adminSaleBatches.push(data);
      auditEconomy("SHOP_SALE_BATCH_NEW", data.id, "Limited Coat", input.auditReason, null, { ...data });
    }
  }

  else if (admin && path === "/api/admin/event-gifts/report" && request.method === "GET") {
    const days = Number(url.searchParams.get("days")) || 30;
    const today = new Date(Date.now() + 7 * 3600000).toISOString().slice(0, 10);
    const from = Date.parse(today + "T00:00:00+07:00") - (days - 1) * 86400000;
    const accountsInPeriod = eventClaim && Date.parse(eventClaim.createdAtUtc) >= from ? 1 : 0;
    data = { gifts: eventGift ? [eventGift] : [], accountsInPeriod,
      campaigns: eventGift && eventClaim ? { [eventGiftId]: {
        accountsInPeriod, creditsInPeriod: accountsInPeriod ? eventClaim.credits : 0, creditsIssued: eventClaim.credits,
      } } : {} };
  }
  else if (admin && path === "/api/admin/event-gifts" && request.method === "GET") data = eventGift ? [eventGift] : [];
  else if (admin && request.method === "POST" &&
      (path === "/api/admin/event-gifts" || path === `/api/admin/event-gifts/${eventGiftId}`)) {
    if (!input.titleVi || input.credits < 1 || !(Date.parse(input.startsAtUtc) < Date.parse(input.endsAtUtc)) ||
        (eventGift && input.expectedVersion !== eventGift.version)) status = 409;
    else {
      const claimedCount = eventGift?.claimedCount ?? 0;
      eventGift = { id: eventGiftId, titleVi: input.titleVi, titleEn: input.titleEn, credits: input.credits,
        quantity: input.quantity, claimedCount, remaining: input.quantity - claimedCount,
        version: (eventGift?.version ?? 0) + 1, state: claimedCount >= input.quantity ? "SOLD_OUT" : "OPEN",
        startsAtUtc: new Date(input.startsAtUtc).toISOString(), endsAtUtc: new Date(input.endsAtUtc).toISOString() };
      data = eventGift;
    }
  }
  else if (commerce && eventGift && path === `/api/player/me/event-gifts/${eventGiftId}/claim` &&
      request.method === "POST" && input.expectedVersion === eventGift.version) {
    if (!eventClaim) {
      eventClaim = { receiptId: eventReceiptId, credits: eventGift.credits, title: eventGift.titleVi,
        createdAtUtc: new Date().toISOString() };
      eventGift.claimedCount++;
      eventGift.remaining--;
      if (eventGift.remaining === 0) eventGift.state = "SOLD_OUT";
      data = { ...eventClaim, alreadyClaimed: false };
    } else data = { ...eventClaim, alreadyClaimed: true };
  }
  else if (commerce && eventClaim && path === `/api/player/me/wallet/transactions/${eventReceiptId}`) data = {
    entry: { id: eventReceiptId, type: "EVENT_GIFT", eventGiftTitle: eventClaim.title, referenceId: eventGiftId,
      amount: eventClaim.credits, balanceBefore: 100, balanceAfter: 100 + eventClaim.credits,
      createdAtUtc: eventClaim.createdAtUtc, purchase: null },
  };

  else if (admin && path === "/api/admin/shop-promotions" && request.method === "GET") data = {
    items: [{ itemId: outfitId, itemName: "Limited Coat", price: 100 }],
    promotions: promotion ? [{
      ...promotion, purchasesWithOffer: promotedPurchase ? 1 : 0,
      creditsPaid: promotedPurchase ? 70 : 0, creditsDiscounted: promotedPurchase ? 30 : 0, purchasesBefore: 2, purchasesDuring: promotedPurchase ? 1 : 0,
    }] : [],
  };
  else if (admin && path === "/api/admin/shop-promotions" && request.method === "POST") {
    if (input.itemId !== outfitId || input.price !== 70 || !(Date.parse(input.startsAtUtc) < Date.parse(input.endsAtUtc))) status = 400;
    else {
      promotion = { id: promotionId, shopItemId: outfitId, itemName: "Limited Coat", price: 70, originalPrice: 100,
        state: "OPEN", version: 1, startsAtUtc: new Date(input.startsAtUtc).toISOString(), endsAtUtc: new Date(input.endsAtUtc).toISOString() };
      data = promotion;
    }
  }
  else if (admin && path === "/api/admin/announcements" && request.method === "GET") data = announcement ? [announcement] : [];
  else if (admin && path === "/api/admin/announcements" && request.method === "POST") {
    if (!input.bodyVi || !input.bodyEn || !(Date.parse(input.startsAtUtc) < Date.parse(input.endsAtUtc))) status = 400;
    else {
      announcement = { id: announcementId, titleVi: input.titleVi, titleEn: input.titleEn,
        bodyVi: input.bodyVi, bodyEn: input.bodyEn, eventGiftId: input.eventGiftId, blocksNewMatches: input.blocksNewMatches === true, state: "OPEN", version: 1, readCount: 0,
        startsAtUtc: new Date(input.startsAtUtc).toISOString(), endsAtUtc: new Date(input.endsAtUtc).toISOString() };
      data = announcement;
    }
  }
  else if (commerce && path === "/api/player/me/announcements") data = announcement ? [{ ...announcement, isRead: announcement.readCount > 0 }] : [];
  else if (commerce && announcement && path === `/api/player/me/announcements/${announcementId}/read` &&
    request.method === "POST" && input.expectedVersion === announcement.version) {
    announcement.readCount = 1;
    data = { id: announcementId, isRead: true };
  }
  else if (commerce && path === `/api/player/me/wallet/transactions/${promoReceiptId}` && promotedPurchase) data = {
    entry: { id: promoReceiptId, type: "PURCHASE", referenceId: promotionId, amount: -70,
      balanceBefore: 100, balanceAfter: 30, createdAtUtc: "2026-12-08T11:30:00Z",
      purchase: { itemName: "Limited Coat", priceAtPurchase: 70, originalPriceAtPurchase: 100, status: "COMPLETED", shopPromotionId: promotionId } },
  };
  else if (path === "/api/player/me") data = { userId: "fixture", walletBalance: commerce && promotedPurchase ? 30 : commerce && owned ? 100 - toolPrice : 100, level: 1, totalMatches: 0, totalWins: 0, experiencePoints: 0 };
  else if (commerce && path === "/api/shop/items") data = { items: [{ ...item, price: toolPrice, dailyRental: rentalLimit == null ? null : {
    quantity: rentalLimit, soldCount: rentalSold, remaining: Math.max(0, rentalLimit - rentalSold), resetsAtUtc: "2026-12-31T17:00:00Z",
  } }, {
    itemId: outfitId, name: "Limited Coat", category: "CHARACTER_OUTFIT", price: promotion?.price ?? 50, promotion, requiredLevel: 1,
    saleBatch: storefrontSale ? (storefrontSale.returnToRegularSale ? null : storefrontSale)
      : { id: batchId, state: limitedSold ? "SOLD_OUT" : "OPEN", quantity: 1, remaining: limitedSold ? 0 : 1,
        soldCount: limitedSold ? 1 : 0, startsAtUtc: "2026-12-01T00:00:00Z", endsAtUtc: "2026-12-31T00:00:00Z" },
  }].filter(entry => !url.searchParams.get("category") || entry.category === url.searchParams.get("category")),
    page: Number(url.searchParams.get("page")) || 1, totalPages: 1 };
  else if (commerce && path === "/api/shop/purchase" && input.itemId === outfitId) {
    if (promotion && input.expectedPromotionId === promotionId && input.expectedPrice === 70 &&
        input.expectedSaleBatchId === batchId && input.idempotencyKey) {
      promotedPurchase = true;
      limitedSold = true;
      data = { walletBalance: 30 };
    } else if (input.expectedSaleBatchId !== batchId || input.expectedPrice !== 50 || !input.idempotencyKey || promotion) {
      status = 409;
      errorCode = "SHOP_SALE_CHANGED";
    } else {
      limitedSold = true;
      data = { walletBalance: 50 };
    }
  }
  else if (commerce && path === "/api/shop/purchase" && input.itemId === itemId && input.idempotencyKey) {
    if (input.expectedPrice !== toolPrice) { status = 409; errorCode = "SHOP_PRICE_CHANGED"; }
    else if (rentalLimit != null && input.accepts24HourRental !== true) { status = 409; errorCode = "SHOP_SALE_CHANGED"; }
    else {
      owned = true;
      if (rentalLimit != null) {
        rentalSold++;
        rentalExpiry = new Date(Date.now() + 86400000).toISOString();
      }
      data = { walletBalance: 100 - toolPrice, expiresAtUtc: rentalExpiry };
    }
  } else if (commerce && path === "/api/inventory/me") data = { items: promotedPurchase ? [{ itemId: outfitId, itemName: "Limited Coat", category: "CHARACTER_OUTFIT", source: "PURCHASE", pricePaid: 70, walletTransactionId: promoReceiptId }] : owned ? [{ ...item, itemName: item.name, source: "PURCHASE", pricePaid: toolPrice, walletTransactionId: "purchase", expiresAtUtc: rentalExpiry,
    acquiredAtUtc: "2026-12-01T10:00:00Z" }] : [] };
  else if (commerce && path === "/api/inventory/loadout") data = equipped();
  else if (commerce && path === "/api/inventory/loadout/preferred" && input.teamToolId === itemId && owned && input.expectedRevision === loadoutRevision) {
    loadoutRevision++;
    teamTools = [{ itemId, slotId: "TEAM_TOOL_1" }];
    data = equipped();
  } else if (commerce && path === "/api/player/me/wallet/transactions") data = { page: 1, totalPages: 1, items: owned ? [{
    id: "purchase", type: "PURCHASE", amount: -toolPrice, balanceAfter: 100 - toolPrice, itemName: item.name, createdAtUtc: "2026-12-01T10:00:00Z"
  }] : [] };
  else if (commerce && owned && path === "/api/player/me/wallet/transactions/purchase") data = { entry: {
    id: "purchase", type: "PURCHASE", amount: -toolPrice, balanceBefore: 100, balanceAfter: 100 - toolPrice, referenceId: "purchase-ref",
    createdAtUtc: "2026-12-01T10:00:00Z", purchase: { shopItemId: itemId, itemName: item.name, priceAtPurchase: toolPrice, status: "COMPLETED", expiresAtUtc: rentalExpiry }
  } };
  else status = 404;
  response.writeHead(status, { "content-type": "application/json" });
  response.end(JSON.stringify({ success: status === 200, data, message: "fixture", errorCode: errorCode ?? (status === 409 ? "AGREEMENT_VERSION_CHANGED" : null) }));
}).listen(3422, "127.0.0.1");
