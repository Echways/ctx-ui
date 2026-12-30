using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CtxUi.Core.Data.Migrations;

[DbContext(typeof(CtxUiDbContext))]
[Migration("20261230170000_ApiKeyPermissions")]
public sealed class ApiKeyPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Permissions", "ApiKeys", type: "TEXT", nullable: false, defaultValue: "");
        migrationBuilder.Sql("UPDATE ApiKeys SET Permissions = 'full'");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("Restore the pre-migration backup to avoid granting restricted keys full access.");
    }
}
