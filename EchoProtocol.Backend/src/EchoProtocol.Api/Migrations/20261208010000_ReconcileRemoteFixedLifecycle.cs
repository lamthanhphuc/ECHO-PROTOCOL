using EchoProtocol.Api.Data;
using EchoProtocol.Api.Health;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EchoProtocol.Api.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261208010000_ReconcileRemoteFixedLifecycle")]
public sealed class ReconcileRemoteFixedLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(RemoteFixedLifecycleSchema.ReconcileSql);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Application rollback retains the lifecycle state and its protection.
    }
}
