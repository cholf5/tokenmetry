using Tokenmetry.Relay;

// 自建多用户成员管理（docs/selfhost.md「多用户」）：`Tokenmetry.Relay token ...`
// 是离线运维命令，在启动 Web 主机之前分流——同一二进制，Docker 里 docker exec、裸机直接跑。
if (args.Length > 0 && string.Equals(args[0], "token", StringComparison.OrdinalIgnoreCase))
{
    Environment.ExitCode = await RelayTokenCli.RunAsync(args[1..], Console.Out, Console.Error);
    return;
}

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.Out.WriteLine(RelayTokenCli.Usage);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient(); // GitHub OAuth 交换的出站 HttpClient（Task 8）
builder.Services.AddCors(options => options.AddPolicy(
    LeaderboardEndpoints.PublicCorsPolicyName,
    policy => policy.AllowAnyOrigin().AllowAnyHeader().WithMethods("GET"))); // 公开榜单读跨域（设计 §4.3，仅 GET）
builder.Services.AddSingleton(new RelayDatabase(
    Environment.GetEnvironmentVariable("TOKENMETRY_RELAY_DB") ?? "relay.db"));
var app = builder.Build();

var database = app.Services.GetRequiredService<RelayDatabase>();
await database.EnsureCreatedAsync();

// 单租户自举（A15）：env token 非空 = 自建模式（唯一账号）；缺失 = 官方多租户模式（仅 GitHub OAuth）。
var bootstrapToken = Environment.GetEnvironmentVariable("TOKENMETRY_RELAY_TOKEN");
if (!string.IsNullOrEmpty(bootstrapToken))
{
    await RelayDatabase.BootstrapSharedAccountAsync(database, bootstrapToken);
}

// 匿名健康检查（自建编排用）；/api/* 全部要求 Bearer。version = 中继程序集版本（I-056：
// 客户端据此判断是否支持整份快照、设置页显示「中转版本」；版本号不敏感）。
app.MapGet("/health", () =>
    RelayResults.Json(new HealthResponse("ok", RelayVersion.Current), RelayJsonContext.Default.HealthResponse));

// CORS 必须先于 Bearer 中间件：预检 OPTIONS 不带凭据，须由 CORS 中间件短路应答而非落 401。
// 未带策略名的 UseCors 只对挂了 RequireCors 元数据的端点生效——其余端点直通、不加任何 CORS 头。
app.UseCors();

app.Use(async (context, next) =>
{
    // /api/auth 是认证前身份交换（GitHub OAuth），/api/leaderboard 是公开榜单读（设计 §4.3，匿名 + CORS），
    // 两者豁免 Bearer；/api/me/leaderboard 不匹配该前缀，仍走 Bearer。其余 /api/* 全部要求凭据。
    if (context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/api/auth")
        && !context.Request.Path.StartsWithSegments("/api/leaderboard"))
    {
        // TODO(v1 上线项)：限流未内建（设计 §4.5 留给部署层——反代/防火墙；自建文档警示）。
        var token = RelayAuth.ExtractBearerToken(context.Request);
        if (token is null)
        {
            await RelayAuth.UnauthorizedAsync(context);
            return;
        }

        await using var connection = database.OpenConnection();
        var account = await RelayAuth.MapAccountAsync(connection, token);
        if (account is null)
        {
            await RelayAuth.UnauthorizedAsync(context);
            return;
        }

        context.Items[RelayAuth.AccountItemKey] = account;
    }

    await next(context);
});

app.MapGet("/api/me", (HttpContext context) =>
{
    var account = (RelayAccount)context.Items[RelayAuth.AccountItemKey]!;
    return RelayResults.Json(
        new AccountResponse(account.Id, account.Kind, account.DisplayName),
        RelayJsonContext.Default.AccountResponse);
});

app.MapSyncEndpoints();
app.MapDeviceEndpoints();
app.MapGitHubAuthEndpoints();
app.MapLeaderboardEndpoints();
app.MapSettingsEndpoints();
app.MapLeaderboardPage();
app.MapRelayAssets();
app.MapAdminEndpoints();
app.MapAdminPage();

// TODO(v1 上线项)：HTTPS 不在此强制（自建允许 http://，设计 A15；文档警示明文风险，
// 反代终结 TLS 是部署责任）。
app.Run();

// WebApplicationFactory<Program> 的可见入口（集成测试）。
public partial class Program;
