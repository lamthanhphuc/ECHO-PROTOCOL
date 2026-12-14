using EchoProtocol.Api.Services;
using System.Security.Claims;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.DTOs.Auth;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EchoProtocol.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(IAuthService authService, ILogger<AuthController> logger)
    {
        _authService = authService;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<ActionResult<ApiResponse<UserSummaryResponse>>> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _authService.RegisterAsync(request, cancellationToken);
            if (!result.IsSuccess)
            {
                var status = AuthHttpStatusMapper.ToStatusCode(result.ErrorCode!);
                return StatusCode(status, ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
            }

            return StatusCode(
                StatusCodes.Status201Created,
                ApiResponse<UserSummaryResponse>.Ok(result.Data!, result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error in {Action}", nameof(Register));
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail("Internal server error", ErrorCodes.InternalServerError));
        }
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _authService.LoginAsync(request, cancellationToken);
            if (!result.IsSuccess)
            {
                var status = AuthHttpStatusMapper.ToStatusCode(result.ErrorCode!);
                return StatusCode(status, ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
            }

            return Ok(ApiResponse<AuthResponse>.Ok(result.Data!, result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error in {Action}", nameof(Login));
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail("Internal server error", ErrorCodes.InternalServerError));
        }
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPost("logout-current")]
    public async Task<IActionResult> LogoutCurrent(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(JwtTokenService.AdminFamilyClaim), out var familyId))
            return Unauthorized();
        await _authService.LogoutAdminAsync(familyId, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(true, "Logged out"));
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Refresh(
        [FromBody] RefreshTokenRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _authService.RefreshAsync(
                request,
                cancellationToken);

            if (!result.IsSuccess)
            {
                var status = AuthHttpStatusMapper.ToStatusCode(
                    result.ErrorCode!);

                return StatusCode(
                    status,
                    ApiResponse<object>.Fail(
                        result.Message,
                        result.ErrorCode!));
            }

            return Ok(
                ApiResponse<AuthResponse>.Ok(
                    result.Data!,
                    result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unexpected error in {Action}",
                nameof(Refresh));

            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail(
                    "Internal server error",
                    ErrorCodes.InternalServerError));
        }
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<ActionResult<ApiResponse<bool>>> Logout(
        [FromBody] RefreshTokenRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _authService.LogoutAsync(
                request,
                cancellationToken);

            if (!result.IsSuccess)
            {
                var status = AuthHttpStatusMapper.ToStatusCode(
                    result.ErrorCode!);

                return StatusCode(
                    status,
                    ApiResponse<object>.Fail(
                        result.Message,
                        result.ErrorCode!));
            }

            return Ok(
                ApiResponse<bool>.Ok(
                    true,
                    result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unexpected error in {Action}",
                nameof(Logout));

            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail(
                    "Internal server error",
                    ErrorCodes.InternalServerError));
        }
    }

    [Authorize]
    [HttpPost("game-heartbeat")]
    public async Task<IActionResult> GameHeartbeat(
        [FromServices] Data.AppDbContext db, [FromServices] TimeProvider clock, CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] GameHeartbeatRequest? request)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        await GameActivityService.ObserveAsync(db, userId, clock.GetUtcNow().UtcDateTime, ct, request?.SessionId, request?.Quality);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<MeResponse>>> Me(CancellationToken cancellationToken)
    {
        try
        {
            var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(claim, out var userId))
            {
                return Unauthorized(
                    ApiResponse<object>.Fail("Invalid token", ErrorCodes.TokenInvalid));
            }

            var result = await _authService.GetCurrentUserAsync(userId, cancellationToken);
            if (!result.IsSuccess)
            {
                var status = AuthHttpStatusMapper.ToStatusCode(result.ErrorCode!);
                return StatusCode(status, ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
            }

            return Ok(ApiResponse<MeResponse>.Ok(result.Data!, result.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error in {Action}", nameof(Me));
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail("Internal server error", ErrorCodes.InternalServerError));
        }
    }
}
