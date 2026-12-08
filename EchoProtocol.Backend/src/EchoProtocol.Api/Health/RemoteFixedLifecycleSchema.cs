using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Health;

internal static class RemoteFixedLifecycleSchema
{
    // Only the observed production lineage has this ledger entry.
    internal const string ObservedMigration = "20261207061836_AddMatchConfigurationLifecycle";

    internal static async Task<bool> HasKnownHistoryAsync(AppDbContext db, bool requireComplete, CancellationToken ct)
    {
        var expected = db.Database.GetMigrations().Order(StringComparer.Ordinal).ToArray();
        var actual = (await db.Database.GetAppliedMigrationsAsync(ct)).Order(StringComparer.Ordinal).ToArray();
        var candidate = actual.Where(id => id != ObservedMigration).ToArray();
        if (requireComplete && expected.Length != candidate.Length) return false;
        if (!expected.Take(candidate.Length).SequenceEqual(candidate, StringComparer.Ordinal)) return false;

        if (actual.Contains(ObservedMigration, StringComparer.Ordinal))
            return candidate.Contains("20261201145736_PinSalvageRunRules", StringComparer.Ordinal) &&
                   await IsCompatibleAsync(db, ct);

        if (requireComplete || !candidate.Contains("20261104150346_AddRemoteFixedBalanceV1", StringComparer.Ordinal))
            return true;
        return await IsCompatibleAsync(db, ct) ||
               await db.Database.SqlQueryRaw<bool>(BaselineCompatibleSql).SingleAsync(ct);
    }

    internal static Task<bool> IsCompatibleAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQueryRaw<bool>(CompatibleSql).SingleAsync(ct);

    internal static async Task RequireReadyAsync(AppDbContext db)
    {
        var result = await new SchemaHealthCheck(db).CheckHealthAsync(new());
        if (result.Status != Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy)
            throw new InvalidOperationException("Release schema is not ready. Run the controlled migration step.");
    }

    internal static async Task MigrateReleaseAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            var acquired = await db.Database.SqlQueryRaw<bool>(
                """SELECT pg_try_advisory_lock(1145768493, 1) AS "Value" """).SingleAsync();
            if (!acquired) throw new InvalidOperationException("A release schema migration is already running.");
            try
            {
                if (!await HasKnownHistoryAsync(db, requireComplete: false, CancellationToken.None))
                    throw new InvalidOperationException("Release migration rejected an unrecognized migration lineage.");
                await db.Database.MigrateAsync();
                await RequireReadyAsync(db);
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(1145768493, 1)");
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private const string GuardBody = """
        BEGIN
            IF TG_OP = 'DELETE'
                OR (NEW."SnapshotJson", NEW."ContentHash") IS DISTINCT FROM (OLD."SnapshotJson", OLD."ContentHash")
            THEN
                IF OLD."HasBeenActivated" OR OLD."IsActive" OR OLD."IsArchived"
                    OR EXISTS (
                        SELECT 1 FROM "MatchAuthorityBindings" AS match
                        WHERE match."BalanceVersion" = OLD."Version" OR match."SalvageRulesVersion" = OLD."Version"
                    )
                THEN
                    RAISE EXCEPTION 'REMOTE_FIXED_VERSION_IMMUTABLE';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
            END IF;

            IF NEW."IsActive" OR OLD."IsActive" THEN
                NEW."HasBeenActivated" := TRUE;
            END IF;
            IF (NEW."Version", NEW."MapId", NEW."Difficulty", NEW."ProtocolVersion", NEW."CreatedAtUtc")
                IS DISTINCT FROM (OLD."Version", OLD."MapId", OLD."Difficulty", OLD."ProtocolVersion", OLD."CreatedAtUtc")
                OR (OLD."HasBeenActivated" AND NOT NEW."HasBeenActivated")
                OR (NEW."IsArchived" AND (NEW."IsActive" OR NOT NEW."HasBeenActivated"))
            THEN
                RAISE EXCEPTION 'REMOTE_FIXED_VERSION_IMMUTABLE';
            END IF;
            RETURN NEW;
        END;
        """;

    private const string BaselineGuardBody = """
        BEGIN
            IF TG_OP = 'DELETE' THEN
                RAISE EXCEPTION 'REMOTE_FIXED_VERSION_IMMUTABLE';
            END IF;

            IF (to_jsonb(NEW) - 'IsActive') IS DISTINCT FROM (to_jsonb(OLD) - 'IsActive') THEN
                RAISE EXCEPTION 'REMOTE_FIXED_VERSION_IMMUTABLE';
            END IF;

            RETURN NEW;
        END;
        """;

    private const string Guard = """
        SELECT p.prosrc
        FROM pg_trigger t
        JOIN pg_proc p ON t.tgfoid = p.oid
        JOIN pg_language l ON p.prolang = l.oid
        WHERE t.tgrelid = to_regclass('"RemoteFixedBalanceVersions"')
          AND t.tgname = 'trg_rfb_guard_version' AND t.tgtype = 27
          AND NOT t.tgisinternal AND t.tgenabled = 'O' AND t.tgnargs = 0 AND t.tgqual IS NULL
          AND p.proname = 'rfb_guard_version' AND NOT p.prosecdef AND l.lanname = 'plpgsql'
          AND p.pronamespace = (SELECT relnamespace FROM pg_class WHERE oid = t.tgrelid)
        """;

    private const string Columns = """
        SELECT count(*)
        FROM pg_attribute a
        LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attrelid = to_regclass('"RemoteFixedBalanceVersions"') AND NOT a.attisdropped
          AND a.attname IN ('HasBeenActivated', 'IsArchived')
        """;

    private static readonly string BaselineCompatibleSql = $$"""
        SELECT ({{Columns}}) = 0 AND EXISTS (
            SELECT 1 FROM ({{Guard}}) f
            WHERE regexp_replace(f.prosrc, '[[:space:]]+', '', 'g')
                = regexp_replace($baseline${{BaselineGuardBody}}$baseline$, '[[:space:]]+', '', 'g')
        ) AS "Value"
        """;

    private static readonly string CompatibleSql = $$"""
        SELECT (
            ({{Columns}}
             AND a.atttypid = 'bool'::regtype AND a.attnotnull
             AND pg_get_expr(d.adbin, d.adrelid) = 'false') = 2
          AND EXISTS (
            SELECT 1 FROM pg_index i
            WHERE i.indrelid = to_regclass('"RemoteFixedBalanceVersions"')
            AND i.indexrelid = to_regclass('"UX_RemoteFixedBalance_Active"')
            AND i.indisunique AND i.indisvalid AND i.indisready AND i.indnatts = 3
            AND pg_get_indexdef(i.indexrelid, 1, true) = '"MapId"'
            AND pg_get_indexdef(i.indexrelid, 2, true) = '"Difficulty"'
            AND pg_get_indexdef(i.indexrelid, 3, true) = '"ProtocolVersion"'
            AND pg_get_expr(i.indpred, i.indrelid) = '"IsActive"')
          AND EXISTS (
            SELECT 1 FROM ({{Guard}}) f
            WHERE regexp_replace(f.prosrc, '[[:space:]]+', '', 'g')
                = regexp_replace($lifecycle${{GuardBody}}$lifecycle$, '[[:space:]]+', '', 'g'))
        ) AS "Value"
        """;

    internal static readonly string ReconcileSql = $$"""
        LOCK TABLE "RemoteFixedBalanceVersions" IN ACCESS EXCLUSIVE MODE;
        DO $reconcile$
        BEGIN
            IF (SELECT "Value" FROM ({{CompatibleSql}}) structure) THEN
                RETURN;
            END IF;
            IF EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{{ObservedMigration}}') THEN
                RAISE EXCEPTION 'Release 01: observed lifecycle schema differs from its recorded contract';
            END IF;

            IF NOT (SELECT "Value" FROM ({{BaselineCompatibleSql}}) structure) THEN
                RAISE EXCEPTION 'Release 01: unrecognized baseline lifecycle schema';
            END IF;

            ALTER TABLE "RemoteFixedBalanceVersions"
                ADD COLUMN "HasBeenActivated" boolean NOT NULL DEFAULT false,
                ADD COLUMN "IsArchived" boolean NOT NULL DEFAULT false;
            ALTER TABLE "RemoteFixedBalanceVersions" DISABLE TRIGGER trg_rfb_guard_version;
            -- Existing baseline versions were immutable and their full activation history is unavailable.
            UPDATE "RemoteFixedBalanceVersions" SET "HasBeenActivated" = TRUE;
            CREATE OR REPLACE FUNCTION rfb_guard_version() RETURNS trigger LANGUAGE plpgsql AS $lifecycle$
            {{GuardBody}}
            $lifecycle$;
            ALTER TABLE "RemoteFixedBalanceVersions" ENABLE TRIGGER trg_rfb_guard_version;
            IF NOT (SELECT "Value" FROM ({{CompatibleSql}}) structure) THEN
                RAISE EXCEPTION 'Release 01: reconciled lifecycle schema failed validation';
            END IF;
        END;
        $reconcile$;
        """;
}
