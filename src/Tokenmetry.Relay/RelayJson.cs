using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Tokenmetry.Relay;

/// <summary>
/// 中继端点自身的 JSON source-gen 上下文（camelCase wire）。Native AOT 发布下反射序列化被禁用，
/// 端点响应一律走 <see cref="RelayResults"/> 的 JsonTypeInfo 重载；同步协议的共享形状仍用
/// <c>Tokenmetry.Core.Sync.SyncJsonContext</c>，这里只登记中继独有的请求/响应体。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(AccountResponse))]
[JsonSerializable(typeof(DeviceResponse))]
[JsonSerializable(typeof(DeviceRegistrationRequest))]
[JsonSerializable(typeof(DeviceRenameRequest))]
[JsonSerializable(typeof(AddMemberRequest))]
[JsonSerializable(typeof(AdminMembersResponse))]
[JsonSerializable(typeof(RelayTokenCommands.MemberInfo))]
[JsonSerializable(typeof(RelayTokenCommands.AddedMember))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class RelayJsonContext : JsonSerializerContext;

/// <summary>匿名健康检查响应：<c>{ status, version }</c>（编排存活检查读 status，客户端读 version）。</summary>
internal sealed record HealthResponse(string Status, string Version);

/// <summary>统一错误体：<c>{ error }</c>（旧端点全部返回这个形状，客户端与测试按它判读）。</summary>
internal sealed record ErrorResponse(string Error);

/// <summary>GET /api/me 的账号视图。</summary>
internal sealed record AccountResponse(string Id, string Kind, string? DisplayName);

/// <summary>设备注册/改名的回显体：<c>{ deviceId, name }</c>。</summary>
internal sealed record DeviceResponse(string DeviceId, string Name);

/// <summary>POST /api/devices 请求体。</summary>
internal sealed record DeviceRegistrationRequest(string DeviceId, string Name);

/// <summary>PATCH /api/devices/{id} 请求体。</summary>
internal sealed record DeviceRenameRequest(string Name);

/// <summary>POST /api/admin/members 请求体。</summary>
internal sealed record AddMemberRequest(string? Name);

/// <summary>GET /api/admin/members 响应体：<c>{ members: [...] }</c>。</summary>
internal sealed record AdminMembersResponse(IReadOnlyList<RelayTokenCommands.MemberInfo> Members);

/// <summary>
/// 端点结果工厂：所有带 JSON 体的响应都必须经这里（显式 JsonTypeInfo），
/// 否则 Native AOT 下会在运行时抛「reflection-based serialization has been disabled」。
/// </summary>
internal static class RelayResults
{
    public static IResult Json<T>(T value, JsonTypeInfo<T> jsonTypeInfo, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, jsonTypeInfo, statusCode: statusCode);

    public static IResult Error(string message, int statusCode = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message), RelayJsonContext.Default.ErrorResponse, statusCode: statusCode);
}
