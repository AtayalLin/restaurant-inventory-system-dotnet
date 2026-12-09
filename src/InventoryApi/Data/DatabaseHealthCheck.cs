using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventoryApi.Data;

/// <summary>健康檢查：連得到資料庫才算正常（GET /health 回 Healthy／Unhealthy）</summary>
public class DatabaseHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy("資料庫連線正常")
            : HealthCheckResult.Unhealthy("無法連線到資料庫");
}
