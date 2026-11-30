# AED V02 native demo runbook

All scenarios below are NOT NATIVE VERIFIED for this candidate. CONDITIONAL means source has a plausible path, not a guaranteed selected action or a passed native test. Use the exact qualified Backend/player candidate, Adaptive / Normal / SciFi / Expedition, two authenticated historically eligible QA players, existing isolated databases and manual input. Never use debug gameplay actions, forced revisions, seeded history or navigation overrides. Fixed fallback is a blocker for an Adaptive demo, not a substitute.

Ctrl+Shift+0 toggles the read-only HUD. Ctrl+Shift+9 toggles compact/details; Ctrl+Shift+8 changes the detailed page. Compact retains the last observed runtime change through later HOLD/ABORT. Detailed distinguishes proposed, approved, Host committed, parameter applied, receipt verified and gameplay UNKNOWN. An existing validated behavior observation is required before claiming a gameplay effect; neither the receipt nor a configuration field proves behavior. UNKNOWN cooldown remaining or finer eligibility reasons mean the current runtime interface does not expose them.

For every scenario correlate match ID, revision, decision ID, immutable source fingerprint, causal episode ID and user, Host/client readback, effect event and receipt. Actual moving CHASE samples must exclude stationary movement, attacks, obstacles and animation/state transitions. Configured speed, NavMeshAgent target speed and velocity are separate observations.

Common HOLD/recovery: HOLD_SOURCE_CAPTURE_EXCLUDED requires resolving the actual exclusion; do not reuse invalid evidence. HOLD_SOURCE_EXPIRED requires new legitimate telemetry. HOLD_SAFE_WINDOW_CLOSED requires genuinely leaving danger and completing revival/objective operations. HOLD_RELIEF_CAUSE_UNVERIFIED or consumed evidence requires a distinct independently verified episode. HOLD_PACING_COOLDOWN requires waiting or a distinct severe episode under existing rules. ResourceAccess UNKNOWN requires independently verified authored route coverage, never forced reachability. Compatibility/configuration HOLD requires authorized compatible settings, not a widened whitelist. Missing recipient need, wrong active zone, fully materialized optional budget, no next-zone reservations, blocked placement direction/materiality, exhausted quota and unavailable historical competence remain legitimate blockers.

## ChaseSpeed — CONDITIONAL, not native verified

- Start/configuration: Normal Adaptive; legacy absolute tiers or verified relative compatibility; tier above minimum.
- Player actions: A player is genuinely downed by Stalker; teammate revives using a real First Aid Kit.
- Evidence: Verified STALKER_DOWN impact and PLAYER_REVIVED; fresh source; unconsumed canonical episode.
- Window: First verified safe window: everyone alive, no pursuit/attack/revive/objective operation.
- Transition: 7.5 -> 7 tier (absolute 7 m/s; relative 90% of locked baseline, subject to patrol floor).
- Observe: Host controller readback, NavMeshAgent.speed, moving CHASE velocity, receipt; blocked/attack samples excluded.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## DetectionAcquireSeconds — CONDITIONAL, not native verified

- Start/configuration: ChaseSpeed at permitted minimum; detection below maximum.
- Player actions: A distinct legitimate Stalker down and real revival after earlier consumed episode.
- Evidence: Fresh independently verified down, not the consumed alias; rapid-detection-specific cause is not in the current contract.
- Window: Safe window.
- Transition: 1.25 -> 1.5 seconds tier; relative mode resolves against locked baseline.
- Observe: Actual detection acquisition readback; observe a later legitimate detection; configured duration alone is not behavior proof.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## HearingMultiplier — CONDITIONAL, not native verified

- Start/configuration: Speed/detection/post-chase earlier priorities exhausted; hearing above minimum.
- Player actions: A distinct legitimate relevant Stalker failure; make normal audible noise later to observe response.
- Evidence: Fresh Stalker cause or complete eligible pressure; InvestigationNoiseId does not alone certify noise-driven detection causality.
- Window: Safe window.
- Transition: 1 -> 0.85 tier; relative resolution uses existing approved contract.
- Observe: Hearing runtime multiplier plus actual later reaction range; no independent noise-specific selection claim.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## SearchSeconds — CONDITIONAL, not native verified

- Start/configuration: Earlier ordinary-down relief priorities exhausted; search above minimum.
- Player actions: A distinct verified Stalker failure, then legitimately break line of sight and observe a later search.
- Evidence: Unconsumed relevant failure; prolonged SEARCH by itself is not an independently reconstructed causal trigger.
- Window: Safe window.
- Transition: 2.25 -> 1.5 tier.
- Observe: Search runtime readback and subsequent real search duration; observation/cancellation may shorten search.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## PostChaseCooldownSeconds — CONDITIONAL, not native verified

- Start/configuration: Speed at minimum and detection at maximum; cooldown below maximum.
- Player actions: A distinct real Stalker down/revive or another independently eligible Stalker failure.
- Evidence: New causal episode; repeated raw samples of an old chase cannot substitute for it.
- Window: Safe window.
- Transition: 18 -> 28 seconds tier.
- Observe: Applied pacing readback and real post-chase recovery interval; separate unrelated recovery/protection windows.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## SpecialCooldownSeconds — BLOCKED, not native verified

- Start/configuration: Requires independently relevant special pressure or score-based eligibility under existing policy.
- Player actions: Play legitimate authored special encounters; preserve their logs.
- Evidence: Current verified opportunities do not expose a dedicated independently attributable special cause; ordinary down must not select this action.
- Window: Safe window; existing special/fairness restrictions.
- Transition: 420 -> 540 tier if independently eligible.
- Observe: Runtime special cooldown field and later actual encounter spacing; field changes alone do not demonstrate behavior.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## CabinetAmbushEnabled — CONDITIONAL, not native verified

- Start/configuration: Authorized Cabinet policy, compatible automatic balance, zones 1/2 and reserved single positive slot.
- Player actions: Use an authored cabinet with legitimate clue/counterplay conditions; avoid debug actions.
- Evidence: For enabling: full evidence and eligible competence/pressure envelope; valid Cabinet clues for encounter. Down alone does not establish Cabinet cause.
- Window: Safe window for policy; live encounter separately revalidates target/clue/door/cancellation.
- Transition: 0 -> 1 permission (or independently eligible 1 -> 0 relief).
- Observe: Policy permission distinct from actual Cabinet phase, warning, approach, ambush/cancellation; no extra protection grants.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## Zone1MinionCap — CONDITIONAL, not native verified

- Start/configuration: Zone 1 active; cap above relief minimum.
- Player actions: Experience legitimate Minion harassment/slow/core or tool loss and recover to safety.
- Evidence: Verified MINION_SLOW/CORE_DROP/TOOL_LOSS with corroborating world/lifecycle evidence or independently sufficient Minion pressure.
- Window: No active Minion harassment and other safe-window gates.
- Transition: 1 -> 0 tier; relative cap decreases locked baseline by one.
- Observe: PlayerSpawner cap readback versus active network object count; do not promise immediate despawn.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## Zone2MinionCap — CONDITIONAL, not native verified

- Start/configuration: Zone 2 active; cap above minimum.
- Player actions: Complete Zone 1 normally, encounter real Zone 2 Minions, then reach safety.
- Evidence: Independent verified Zone 2 Minion cause; Zone 1 evidence alone does not authorize wrong-zone adjustment.
- Window: Zone 2 safe window.
- Transition: 2 -> 1 tier; relative cap baseline minus one.
- Observe: Active Zone 2 cap/count and subsequent spawn behavior.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## Zone3AdaptiveMinionCap — CONDITIONAL, not native verified

- Start/configuration: Zone 3 active; compatible automatic baseline supporting the relative tier; approved bounds.
- Player actions: Progress normally to Zone 3 and experience real Minion pressure.
- Evidence: Verified active-zone Minion cause; population and pressure-slot accounting.
- Window: Zone 3 safe window and world-pressure handoff restrictions.
- Transition: 0 -> -1 tier only where relative resolution is valid; otherwise HOLD.
- Observe: Resolved nonnegative cap versus actual population; observe real spawn suppression, not invented removal.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## ResourceGrade — CONDITIONAL, not native verified

- Start/configuration: Recipient-specific verified shortage; next-zone unspawned reservations and authored reachable markers.
- Player actions: Use/drop/lose tools through legitimate inventory lifecycle, reach the next phase boundary before its reservations spawn.
- Evidence: Verified relevant need; TRUE/FALSE/UNKNOWN navigation preserved; direction and material-placement proof required.
- Window: Legitimate next-zone transition; safety and reservation preview must pass.
- Transition: 0 -> 1 relief grade; grade 3 additionally requires emergency evidence.
- Observe: Reservation grade, recipient-specific proposed marker changes, actual later spawn and receipt; no immediate current-zone relocation.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## OptionalToolBudget — CONDITIONAL, not native verified

- Start/configuration: Compatible automatic balance or authorized existing budget model; budget capacity and unmaterialized optional slots.
- Player actions: Legitimately consume available tools, establish verified scarcity before future optional zones materialize.
- Evidence: Verified ResourceManagement need with known routes and materializable budget.
- Window: Safe window; already materialized budget cannot be rewritten.
- Transition: 1 -> 2 only within authorized initial capacity/mask; otherwise HOLD.
- Observe: Optional budget, materialized count, future reservations and actual later optional spawn.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## SupportTool — CONDITIONAL, not native verified

- Start/configuration: Verified recipient need and valid authored support marker; ordinary quota 2 or emergency quota 1 available.
- Player actions: Create real shortage through normal use/loss; for emergency a player is genuinely downed and a living teammate remains.
- Evidence: Verified resource need and recipient-specific placement/reachability; resource UNKNOWN remains HOLD.
- Window: Ordinary safe window or existing emergency support window; quota and cooldown.
- Transition: Existing ORDINARY/EMERGENCY action; not a new plan tier.
- Observe: Actual spawned network object/tool ID, quota consumption, pickup/use and persisted receipt.
- HOLD/recovery: apply the common gates above; preserve evidence and do not force selection.

## Finish and reconcile

Complete the match normally. Require MATCH_ENDED and capture seal NONE, terminal telemetry persistence, applied decision/receipt reconciliation, completed profile processing and ACTIVE eligible Survival/Noise profiles for both players. A second incomplete match in the same launcher evidence directory does not count as terminal proof. Preserve Host/Client logs, native world/readback JSONL, PostgreSQL decisions/receipts and Mongo accepted event IDs. No academic or production acceptance is implied by source tests.
