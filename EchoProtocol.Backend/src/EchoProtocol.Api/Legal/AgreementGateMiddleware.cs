using System.Security.Claims;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Legal;

public sealed class AgreementGateMiddleware(RequestDelegate next)
{
    public static bool RequiresAcceptance(string path, string method)
    {
        path = path.TrimEnd('/').ToLowerInvariant();
        // Match complete route segments; bootstrap, consent, public catalogues,
        // provider callbacks and independently authorized admin routes stay outside this policy.
        return Under("/api/match-authority") || Under("/api/matches")
            || Under("/api/rooms") || Under("/api/telemetry") || Under("/api/scenarios")
            || Under("/api/inventory") || Under("/api/payments/orders")
            || Under("/api/salvage/checkpoints") || path == "/api/profiles/ai/me"
            || path == "/api/leaderboards"
            || Under("/api/player/me") || path is "/api/player/cosmetics/reconcile"
                or "/api/player/cosmetics/equip" or "/api/shop/purchase" or "/api/shop/purchases";

        bool Under(string route) => path == route || path.StartsWith(route + "/", StringComparison.Ordinal);
    }

    public async Task InvokeAsync(HttpContext context, AppDbContext db)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && RequiresAcceptance(context.Request.Path.Value ?? "", context.Request.Method))
        {
            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                || !await db.UserAgreementAcceptances.AsNoTracking().AnyAsync(a => a.UserId == userId
                    && a.BundleVersion == AgreementCatalog.Version && a.ContentSha256 == AgreementCatalog.Hash,
                    context.RequestAborted))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(
                    "Review and accept the current policies before playing or purchasing.", "AGREEMENT_REQUIRED"), context.RequestAborted);
                return;
            }
        }
        await next(context);
    }
}
