using EchoProtocol.Api.Configurations;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EchoProtocol.Api.Health;

public sealed class MongoDatabaseHealthCheck : IHealthCheck
{
    private readonly IMongoClient _client;
    private readonly string _databaseName;

    public MongoDatabaseHealthCheck(
        IMongoClient client,
        IOptions<MongoDbSettings> settings)
    {
        _client = client;
        _databaseName = settings.Value.DatabaseName;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var hello = await _client
                .GetDatabase(_databaseName)
                .RunCommandAsync<BsonDocument>(
                    new BsonDocument("hello", 1),
                    cancellationToken: cancellationToken);

            var router = hello.GetValue("msg", "").Equals(new BsonString("isdbgrid"));
            if ((!router && !hello.Contains("setName")) ||
                !hello.GetValue("isWritablePrimary", false).ToBoolean() ||
                hello.GetValue("logicalSessionTimeoutMinutes", BsonNull.Value).IsBsonNull ||
                hello.GetValue("maxWireVersion", 0).ToInt32() < (router ? 8 : 7))
                return HealthCheckResult.Unhealthy("Telemetry requires a writable replica set or transaction-capable router.");

            return HealthCheckResult.Healthy("MongoDB transaction topology available.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "MongoDB connectivity check failed.",
                ex);
        }
    }
}
