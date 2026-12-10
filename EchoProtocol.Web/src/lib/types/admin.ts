import type { PagedResponse, UserRole } from "./common";
import type { PaymentStatus } from "./payment";

export interface AdminUser {
  hasRecentGameHeartbeat?: boolean;
  lastGameHeartbeatAtUtc?: string | null;
  isConnectedToSession?: boolean;
  lastSessionActivityAtUtc?: string | null;
  userId: string;
  username: string;
  displayName: string | null;
  email: string;
  role: UserRole;
  status: "ACTIVE" | "LOCKED";
  level?: number | null;
  walletBalance: number | null;
  totalMatches: number | null;
  totalWins: number | null;
  createdAtUtc: string;
}

export interface AdminExperienceReceipt {
  id: string;
  amount: number;
  levelBefore: number;
  levelAfter: number;
  experienceAfter: number;
  adminUserId: string;
  reason: string;
  createdAtUtc: string;
}

export interface AdminUserProgression {
  profile: { level: number; experiencePoints: number; lifetimeExperiencePoints: number };
  grants: AdminExperienceReceipt[];
}

export interface AdminDashboard {
  observedAtUtc: string;
  onlinePlayersEstimate: number;
  activeRooms: number;
  activeMatches: number;
  registeredPlayers: number;
  profileProcessing?: {
    pending: number;
    processing: number;
    expiredLeases: number;
    failed: number;
  };
  recentRooms: Array<{
    roomInstanceId: string;
    fusionSessionName: string;
    hostUsername: string;
    currentMatchId: string | null;
    createdAtUtc: string;
    leaseExpiresAtUtc: string;
    activatedAtUtc: string | null;
    closedAtUtc: string | null;
    matchInProgress?: boolean;
    adminCloseRequested?: boolean;
    hostExecutedAtUtc?: string | null;
  }>;
}

export interface AdminFinanceReport {
  fromUtc: string;
  toUtc: string;
  paidTotals: { currency: string; amount: number; orders: number }[];
  creditsAdded: number;
  creditsSpent: number;
  purchaseCount: number;
  topItems: { itemId: string; name: string; purchases: number; creditsSpent: number }[];
  awaitingCredits: { paymentOrderId: string; userId: string; username: string; amount: number; currency: string; paidAtUtc: string }[];
  awaitingCreditsCount: number;
  withoutPurchase: { userId: string; username: string; balance: number; creditsAdded: number; lastTopUp: string }[];
  withoutPurchaseCount: number;
}

export interface AdminPayment {
  isWalletTopUp?: boolean;
  creditsCredited?: number | null;
  walletCreditAmount?: number | null;
  paymentOrderId: string;
  userId: string;
  username: string;
  displayName: string | null;
  provider: string;
  productReference: string;
  amount: number;
  currency: string;
  status: PaymentStatus;
  createdAtUtc: string;
  paidAtUtc: string | null;
  fulfilledAtUtc: string | null;
}

export interface AdminWalletTransaction {
  transactionId: string;
  actorAdminUserId: string | null;
  actorAdminUsername: string | null;
  userId: string;
  username: string;
  displayName: string | null;
  type: "MATCH_REWARD" | "PURCHASE" | "PAYMENT_FULFILLMENT" | "ADMIN_GRANT" | "EVENT_GIFT";
  amount: number;
  balanceBefore: number;
  balanceAfter: number;
  reference: string;
  description: string;
  createdAtUtc: string;
}

export interface AdminPurchase {
  purchaseId: string;
  userId: string;
  username: string;
  displayName: string | null;
  shopItemId: string;
  shopItemName: string;
  category: string;
  priceAtPurchase: number;
  walletTransactionId: string;
  status: "COMPLETED";
  createdAtUtc: string;
}

export interface AdminPaymentDetail {
  order: AdminPayment & {
    email: string;
    providerOrderId: string | null;
    providerTransactionId: string | null;
    purpose: string;
    updatedAtUtc: string;
    expiresAtUtc: string | null;
    fulfillmentReference: string | null;
  };
  checkout: {
    checkoutSequenceId: number;
    provider: string;
    providerOrderId: string;
    providerPaymentLinkId: string | null;
    checkoutUrl: string | null;
    status: "RESERVED" | "READY";
    reservedAtUtc: string;
    readyAtUtc: string | null;
  } | null;
  providerEvents: Array<{
    paymentProviderEventId: string;
    provider: string;
    providerEventId: string;
    providerOrderId: string;
    amount: number;
    currency: string | null;
    normalizedStatus: "PAID" | "FAILED" | "UNKNOWN";
    processingOutcome: string;
    verificationStatus: string;
    receivedAtUtc: string;
    processedAtUtc: string | null;
  }>;
  fulfillment: {
    fulfillmentReference: string;
    kind: "WALLET_CREDIT" | "INVENTORY_ITEM";
    walletTransactionId: string | null;
    inventoryItemId: string | null;
    completedAtUtc: string;
  } | null;
  walletTransaction: AdminWalletTransaction | null;
}

export type AdminUsersPage = PagedResponse<AdminUser>;
export type AdminPaymentsPage = PagedResponse<AdminPayment>;
export type AdminWalletTransactionsPage = PagedResponse<AdminWalletTransaction>;
export type AdminPurchasesPage = PagedResponse<AdminPurchase>;

export interface AdminMatch {
  matchId: string;
  roomSessionId: string | null;
  fusionSessionName?: string | null;
  hostUserId: string;
  hostUsername: string;
  balanceSource?: string | null;
  balanceVersion?: string | null;
  salvageRulesVersion?: string | null;
  mapId: string | null;
  difficulty: string | null;
  status: "Lobby" | "InMatch" | "Ended";
  isLive: boolean;
  wasStopped: boolean;
  outcome: "WIN" | "LOSE" | null;
  durationSeconds?: number | null;
  rewardStatus?: "Pending" | "Completed" | "PENDING" | "COMPLETED" | null;
  playerCount: number;
  connectedCount: number;
  isFlagged: boolean;
  leaseExpiresAtUtc: string;
  startedAtUtc: string | null;
  endedAtUtc: string | null;
}
export type AdminMatchesPage = PagedResponse<AdminMatch>;
export interface AdminProfileJob {
  matchId: string;
  roomCode: string | null;
  mapId: string | null;
  endedAtUtc: string | null;
  hasMatch: boolean;
  status: "FAILED" | "EXPIRED";
  attempts: number;
  lastError: string;
}
export type AdminProfileJobsPage = PagedResponse<AdminProfileJob> & { reasons: string[] };
export interface AdminRoomSession {
  roomInstanceId: string;
  fusionSessionName: string;
  region: string;
  actualRegion: string | null;
  hostUserId: string;
  hostUsername?: string | null;
  createdAtUtc: string;
  activatedAtUtc: string | null;
  leaseExpiresAtUtc?: string;
  currentMatchId: string | null;
  matchPublished: boolean;
  closedAtUtc: string | null;
  closeReason: string | null;
  hostExecutedAtUtc: string | null;
  adminCloseRequested?: boolean | null;
  matchInProgress?: boolean | null;
}
export interface AdminMatchDetail {
  match: AdminMatch;
  players: Array<{
    userId: string;
    username: string;
    displayName: string | null;
    fusionActorNumber: number;
    participated: boolean;
    hadGameplayDisconnect: boolean;
    boundAtUtc: string;
    lastSeenAtUtc: string;
    disconnectedAtUtc: string | null;
    kickedAtUtc: string | null;
  }>;
}
export interface AdminModerationAction {
  id: string;
  targetId: string;
  targetUserId: string | null;
  action: "FLAG_MATCH" | "CLEAR_MATCH" | "STOP_MATCH" | "KICK_PLAYER" | "FLAG_USER" | "CLEAR_USER" | "LOCK_USER" | "UNLOCK_USER";
  adminUserId: string;
  reason: string;
  createdAtUtc: string;
  hostExecutedAtUtc: string | null;
}

export interface ChatWordsData {
  words: string[];
  updatedAtUtc: string | null;
}

export interface RemoteFixedVersion {
  version: string;
  mapId: "SciFi" | "Scene_A" | "Scene_B" | "Salvage_SciFi";
  difficulty: "EASY" | "NORMAL" | "HARD";
  protocolVersion: "RFB-1" | "SALVAGE-1";
  contentHash: string;
  isActive: boolean;
  hasBeenActivated: boolean;
  isArchived: boolean;
  createdAtUtc: string;
}

export interface RemoteFixedVersionDetail extends RemoteFixedVersion {
  snapshotJson: string;
  activeVersion: string | null;
  canRollback: boolean;
  previousActiveVersion: string | null;
}
export interface CreateRemoteFixedVersionRequest {
  version: string;
  mapId: RemoteFixedVersion["mapId"];
  difficulty: "EASY" | "NORMAL" | "HARD";
  snapshotJson: string;
}
export interface RemoteFixedActivationRequest { expectedActiveVersion: string; reason: string; }
export interface RemoteFixedActivationResponse {
  previousActiveVersion: string | null;
  activeVersion: string | null;
  changed: boolean;
}
export interface RemoteFixedAudit {
  id: string; action: "CREATE" | "ACTIVATE" | "DEACTIVATE" | "EDIT" | "UPDATE" | "DELETE" | "ARCHIVE" | "ROLLBACK"; mapId: string; difficulty: string;
  previousVersion: string | null; targetVersion: string | null; adminUserId: string; reason: string; createdAtUtc: string;
}
export interface RemoteFixedStatus {
  remoteFixedEnabled: boolean;
  matchDataPolicy: "STANDARD" | "TEST_ONLY";
  protocolVersion: "RFB-1";
  supportedMaps: string[];
}
export type RemoteFixedVersionsPage = PagedResponse<RemoteFixedVersion>;
export type RemoteFixedHistoryPage = PagedResponse<RemoteFixedAudit>;
export interface UnityBalanceDefaults {
  available: boolean;
  gameVersion?: string;
  profiles?: Array<{
    mapId: string; difficulty: string; patrolSpeed: number; chaseSpeed: number; detectionSeconds: number;
    searchSeconds: number; hearingMultiplier: number; specialCooldownSeconds: number;
    zone1Minions: number; zone2Minions: number; zone3Minions: number; toolsPerZone: number; revivesPerZone: number;
    maxHealth?: number; walkSpeed?: number; sprintSpeed?: number; maxStamina?: number; roamSpeed?: number; trackSpeed?: number;
  }>;
}
export type SalvageRules = {
  daySeconds: number;
  baseQuota: number;
  earlyQuotaStep: number;
  lateQuotaStep: number;
  lootBudgetPercent: number;
  prices: number[];
  dailyStock: number[];
  runLimits: number[];
  mainLimit: number;
  minionLimit: number;
  mainSecondDay: number;
  mainThirdDay: number;
  minionIncreaseDays: number[];
  mainDamage: number[];
  minionDamagePercent: number;
  fixedProgression: boolean;
};
