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
        // Older versions treat every key as unrestricted. Require explicit revocation first.
        migrationBuilder.Sql("""
            CREATE TEMP TABLE DowngradeGuard (RestrictedKeys INTEGER CONSTRAINT RevokeRestrictedKeysFirst CHECK (RestrictedKeys = 0));
            INSERT INTO DowngradeGuard SELECT COUNT(*) FROM ApiKeys WHERE Permissions <> 'full';
            DROP TABLE DowngradeGuard;
            ALTER TABLE ApiKeys DROP COLUMN Permissions;
            """);
    }
}
