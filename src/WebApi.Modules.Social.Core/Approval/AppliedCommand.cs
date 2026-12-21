namespace soft.square.net.WebApi.Modules.Social.Core.Approval;

/// <summary>
/// A workflow command the module carried out, kept so that the engine sending it again gets the same answer and nothing changes
/// twice. Saved in the same transaction as the post it changed; the command id is unique per tenant.
/// </summary>
public sealed class AppliedCommand : ITenantOwned
{
    public const int IdLength = 128;
    public const int HashLength = 64;
    public const int ResponseLength = 2000;

    private AppliedCommand() { } // EF Core

    public Guid Id { get; private set; }
    public string TenantId { get; set; } = "";
    public string CommandId { get; private set; } = "";
    public string RequestHash { get; private set; } = "";
    public string ResponseJson { get; private set; } = "";
    public DateTimeOffset At { get; private set; }

    public static AppliedCommand Of(string commandId, string requestHash, string responseJson, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), CommandId = commandId, RequestHash = requestHash, ResponseJson = responseJson, At = now };
}
