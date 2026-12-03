import { createServer } from "node:http";
import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";

// Production-mode Web tests only: no QA/production backend or persisted database.
const source = readFileSync(new URL("../../../src/content/policies.json", import.meta.url));
const bundle = JSON.parse(source);
let version = bundle.bundleVersion;
let acceptedVersion = null;
let submissions = [];
let fulfilled = false;
const orderId = "fixture-owner-payment";
const fixtureTime = "2026-12-01T12:00:00Z";
const hash = () => createHash("sha256").update(version).digest("hex");
createServer(async (request, response) => {
  const path = new URL(request.url, "http://127.0.0.1").pathname;
  let body = "";
  for await (const part of request) body += part;
  const input = body ? JSON.parse(body) : {};
  const tokenPayload = request.headers.authorization?.split(".")[1];
  const player = tokenPayload ? JSON.parse(Buffer.from(tokenPayload, "base64url")) : null;
  const owner = player?.sub === "fixture";
  const order = {
    paymentOrderId: orderId, productReference: "Fixture wallet top-up", amount: 10000, currency: "VND",
    status: fulfilled ? "FULFILLED" : "PENDING_PAYMENT", createdAtUtc: fixtureTime, updatedAtUtc: fixtureTime,
  };
  const history = (items) => ({ items, page: 1, totalPages: items.length ? 1 : 0 });
  let data = null, status = 200;
  if (path === "/__fixture") {
    if (request.method === "POST") {
      acceptedVersion = input.acceptance ?? null;
      if (!input.version) submissions = [];
      version = input.version ?? bundle.bundleVersion;
      fulfilled = input.fulfilled === true;
    }
    data = { submissions };
  } else if (path === "/api/agreements/documents") {
    const documents = bundle.documents.map((document, index) =>
      version === "renewed-version" && index === 0 ? { ...document, titleVi: "Renewed agreement fixture" } : document);
    data = { bundle: { ...bundle, bundleVersion: version, documents }, contentSha256: hash() };
  }
  else if (path === "/api/agreements/status") data = { accepted: acceptedVersion === version, bundleVersion: version, contentSha256: hash() };
  else if (path === "/api/agreements/accept") {
    if (input.bundleVersion !== version || input.contentSha256 !== hash()) status = 409;
    else if (!["adultConfirmed", "warningAcknowledged", "termsAccepted", "privacyNoticeAcknowledged", "communityAccepted", "transactionsAccepted"].every(key => input[key] === true)) status = 400;
    else { acceptedVersion = version; data = { accepted: true }; }
    submissions.push({ bundleVersion: input.bundleVersion, status });
  } else if (path === "/api/player/me") {
    data = {
      userId: player?.sub, displayName: owner ? "Portal fixture owner" : "Portal fixture peer",
      walletBalance: owner ? (fulfilled ? 180 : 100) : 40, level: 1, totalMatches: 0, totalWins: 0, experiencePoints: 0,
    };
  } else if (path === "/api/payments/orders" && request.method === "GET") data = history(owner ? [order] : []);
  else if (path === `/api/payments/orders/${orderId}`) {
    if (owner) data = order;
    else status = 403;
  } else if (path === "/api/shop/purchases") {
    data = history(owner ? [{ purchaseId: "fixture-purchase", itemName: "Fixture owner purchase",
      category: "CHARACTER", pricePaid: 20, status: "COMPLETED", purchasedAtUtc: fixtureTime }] : []);
  }
  else status = 404;
  response.writeHead(status, { "content-type": "application/json" });
  response.end(JSON.stringify({ success: status === 200, data, message: "fixture", errorCode: status === 409 ? "AGREEMENT_VERSION_CHANGED" : null }));
}).listen(3422, "127.0.0.1");
