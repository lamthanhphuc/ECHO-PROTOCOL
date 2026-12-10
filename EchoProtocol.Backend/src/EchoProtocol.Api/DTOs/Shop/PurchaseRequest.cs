using System.Text.Json;
using System.Text.Json.Serialization;

namespace EchoProtocol.Api.DTOs.Shop;

public sealed class PurchaseRequest
{
    public Guid ItemId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;

    public int? ExpectedPrice { get; set; }
    private Guid? _expectedSaleBatchId;
    private Guid? _expectedPromotionId;

    // Older clients omit these fields. An explicit null means the buyer saw no offer.
    internal bool HasSaleBatchExpectation { get; private set; }
    internal bool HasPromotionExpectation { get; private set; }

    public Guid? ExpectedSaleBatchId
    {
        get => _expectedSaleBatchId;
        set
        {
            _expectedSaleBatchId = value;
            HasSaleBatchExpectation = true;
        }
    }

    public Guid? ExpectedPromotionId
    {
        get => _expectedPromotionId;
        set
        {
            _expectedPromotionId = value;
            HasPromotionExpectation = true;
        }
    }

    public bool Accepts24HourRental { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
