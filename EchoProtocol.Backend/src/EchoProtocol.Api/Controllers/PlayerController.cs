using System.Security.Claims;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;
using EchoProtocol.Api.DTOs.Player;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EchoProtocol.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/player")]
public sealed class PlayerController : ControllerBase
{
    private readonly IPlayerProfileService _service;
    private readonly ILogger<PlayerController> _logger;

    public PlayerController(
        IPlayerProfileService service,
        ILogger<PlayerController> logger)
    {
        _service = service;
        _logger = logger;
    }

    [HttpGet("me/wallet/transactions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> WalletTransactions([FromServices] AppDbContext db, CancellationToken ct,
        int page = 1, int pageSize = 20, WalletTransactionType? type = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var offset = ((long)page - 1) * pageSize;
        if (page < 1 || pageSize is < 1 or > 100 || offset > int.MaxValue)
            return BadRequest(ApiResponse<object>.Fail("Invalid pagination", ErrorCodes.ValidationError));

        var query = db.WalletTransactions.AsNoTracking().Where(x => x.Wallet.UserId == userId);
        if (type.HasValue && !Enum.IsDefined(type.Value) || fromUtc >= toUtc)
            return BadRequest(ApiResponse<object>.Fail("Invalid transaction filter", ErrorCodes.ValidationError));
        if (type.HasValue) query = query.Where(x => x.Type == type.Value);
        if (fromUtc.HasValue) query = query.Where(x => x.CreatedAtUtc >= fromUtc.Value.UtcDateTime);
        if (toUtc.HasValue) query = query.Where(x => x.CreatedAtUtc < toUtc.Value.UtcDateTime);
        // All-time totals use a single database snapshot, independent of filters and pagination.
        var ledger = await db.Wallets.AsNoTracking().Where(w => w.UserId == userId)
            .Select(w => new
            {
                FirstBalance = w.Transactions.OrderBy(t => t.CreatedAtUtc).ThenBy(t => t.Id)
                    .Select(t => (int?)t.BalanceBefore).FirstOrDefault(),
                Net = w.Transactions.Sum(t => (long)t.Amount),
                Current = w.Balance
            }).SingleOrDefaultAsync(ct);
        var reconciliation = ledger == null ? null : new
        {
            Opening = ledger.FirstBalance ?? ledger.Current,
            OpeningSource = ledger.FirstBalance.HasValue ? "FIRST_TRANSACTION" : "WALLET_ONLY",
            ledger.Net, ledger.Current,
            Difference = ledger.Current - ledger.Net - (ledger.FirstBalance ?? ledger.Current)
        };
        var totalItems = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
            .Skip((int)offset).Take(pageSize)
            .Select(x => new { x.Id, x.Type, x.Amount, x.BalanceAfter, x.ReferenceId, x.CreatedAtUtc,
                ItemName = x.Type == WalletTransactionType.EVENT_GIFT ? x.Description
                    : x.PurchaseTransaction == null ? null : x.PurchaseTransaction.ShopItem.ItemName })
            .ToArrayAsync(ct);
        return Ok(ApiResponse<object>.Ok(new { reconciliation, items, page, pageSize, totalItems, totalPages = (int)Math.Ceiling((double)totalItems / pageSize) }));
    }

    [HttpGet("me/wallet/transactions/{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> WalletTransaction(Guid id, [FromServices] AppDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var result = await WalletHistory.DetailAsync(db, id, userId, ct);
        return result.IsSuccess ? Ok(ApiResponse<object>.Ok(result.Data!))
            : NotFound(ApiResponse<object>.Fail(result.Message, ErrorCodes.NotFound));
    }

    [HttpGet("me/announcements")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Announcements([FromServices] GameAnnouncementService announcements, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var result = await announcements.GetPlayerAsync(userId, ct);
        return Ok(ApiResponse<object>.Ok(result.Data!));
    }

    [HttpPost("me/announcements/{id:guid}/read")]
    public async Task<IActionResult> MarkAnnouncementRead(Guid id, ReadGameAnnouncement request,
        [FromServices] GameAnnouncementService announcements, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var result = await announcements.MarkReadAsync(userId, id, request.ExpectedVersion, ct);
        return result.IsSuccess ? Ok(ApiResponse<object>.Ok(result.Data!))
            : Conflict(ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
    }

    [HttpGet("me/event-gifts")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> EventGifts([FromServices] EventGiftService gifts, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var result = await gifts.GetPlayerAsync(userId, ct);
        return Ok(ApiResponse<EventGiftView[]>.Ok(result.Data!));
    }

    [HttpPost("me/event-gifts/{id:guid}/claim")]
    public async Task<IActionResult> ClaimGift(Guid id, ClaimEventGift request, [FromServices] EventGiftService gifts, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
        var result = await gifts.ClaimAsync(userId, id, request.ExpectedVersion, ct);
        if (result.IsSuccess)
            return Ok(ApiResponse<EventGiftReceipt>.Ok(result.Data!));
        var error = ApiResponse<object>.Fail(result.Message, result.ErrorCode!);
        return result.ErrorCode == ErrorCodes.NotFound ? NotFound(error) : Conflict(error);
    }

    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<PlayerProfileResponse>>> Me(
        CancellationToken cancellationToken)
    {
        try
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return Unauthorized(ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
            }

            var result = await _service.GetCurrentAsync(userId, cancellationToken);
            if (!result.IsSuccess)
            {
                var status = result.ErrorCode == ErrorCodes.PlayerProfileNotFound
                    ? StatusCodes.Status404NotFound
                    : StatusCodes.Status400BadRequest;
                return StatusCode(status, ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
            }

            return Ok(ApiResponse<PlayerProfileResponse>.Ok(result.Data!, result.Message));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unexpected error in {Action}", nameof(Me));
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail("Internal server error", ErrorCodes.InternalServerError));
        }
    }
}
