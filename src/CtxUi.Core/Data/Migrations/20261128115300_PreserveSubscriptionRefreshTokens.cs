using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CtxUi.Core.Data.Migrations;

[DbContext(typeof(CtxUiDbContext))]
[Migration("20261128115300_PreserveSubscriptionRefreshTokens")]
public sealed class PreserveSubscriptionRefreshTokens : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE OpenIddictTokens AS token
            SET ExpirationDate = NULL
            WHERE token.Type = 'urn:ietf:params:oauth:token-type:refresh_token'
              AND token.Status = 'valid'
              AND julianday(token.ExpirationDate) > julianday('now')
              AND EXISTS (
                  SELECT 1
                  FROM OpenIddictAuthorizations AS grant
                  JOIN DeviceApps AS app ON app.AuthorizationId = grant.Id
                  JOIN Devices AS device ON device.Id = app.DeviceId
                  JOIN Clients AS client ON client.Id = device.ClientId
                  WHERE grant.Id = token.AuthorizationId
                    AND grant.Status = 'valid'
                    AND grant.Subject = token.Subject
                    AND lower(client.Id) = lower(token.Subject)
                    AND device.RevokedAt IS NULL
                    AND client.Enabled = 1
                    AND client.ExpiresAt > CAST(strftime('%s', 'now') AS INTEGER) * 1000
              );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
