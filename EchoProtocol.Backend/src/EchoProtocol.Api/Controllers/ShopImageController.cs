using System.Buffers.Binary;
using System.Text.Json.Serialization;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EchoProtocol.Api.Controllers;

[ApiController]
public sealed class ShopImageController(IMongoDatabase database, AppDbContext db) : ControllerBase
{
    private const int MaxBytes = 256 * 1024;
    private readonly IMongoCollection<BsonDocument> images = database.GetCollection<BsonDocument>("shop_images");

    public sealed record ShopImageRequest([property: JsonRequired] string? Image);

    [AllowAnonymous, HttpGet("api/shop/items/{itemId:guid}/image")]
    public async Task<IActionResult> Get(Guid itemId, CancellationToken ct)
    {
        var image = await images.Find(Filter(itemId)).FirstOrDefaultAsync(ct);
        return image is null ? NotFound() : Ok(ApiResponse<object>.Ok(new { Image = Convert.ToBase64String(image["image"].AsByteArray) }));
    }

    [Authorize(Roles = nameof(UserRole.ADMIN)), HttpPost("api/admin/shop/items/{itemId:guid}/image"), RequestSizeLimit(360_000)]
    public async Task<IActionResult> Save(Guid itemId, ShopImageRequest request, CancellationToken ct)
    {
        if (!await db.ShopItems.AnyAsync(item => item.ItemId == itemId, ct))
            return NotFound(ApiResponse<object>.Fail("Không tìm thấy vật phẩm.", ErrorCodes.NotFound));

        if (request.Image is null)
        {
            await images.DeleteOneAsync(Filter(itemId), ct);
        }
        else
        {
            if (!TryDecode(request.Image, out var bytes))
                return BadRequest(ApiResponse<object>.Fail("Ảnh WebP không hợp lệ hoặc vượt quá 256 KB.", ErrorCodes.ValidationError));
            await images.ReplaceOneAsync(Filter(itemId),
                new BsonDocument { { "_id", itemId.ToString("D") }, { "image", new BsonBinaryData(bytes) } },
                new ReplaceOptions { IsUpsert = true }, ct);
        }

        return Ok(ApiResponse<object>.Ok(new { Saved = true }));
    }

    private static FilterDefinition<BsonDocument> Filter(Guid itemId) =>
        Builders<BsonDocument>.Filter.Eq("_id", itemId.ToString("D"));

    internal static bool TryDecode(string encoded, out byte[] bytes)
    {
        bytes = [];
        if (encoded.Length > (MaxBytes + 2) / 3 * 4) return false;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { return false; }
        return bytes.Length is >= 20 and <= MaxBytes && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
            bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) == bytes.Length - 8 &&
            (bytes.AsSpan(12, 4).SequenceEqual("VP8 "u8) || bytes.AsSpan(12, 4).SequenceEqual("VP8L"u8) ||
             bytes.AsSpan(12, 4).SequenceEqual("VP8X"u8));
    }
}
