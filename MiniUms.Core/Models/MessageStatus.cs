namespace MiniUms.Core.Models;

public static class MessageStatus
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
    public const string Retrying = "Retrying";
    public const string PermanentFail = "PermanentFail";

    public static readonly string[] All = [Pending, Sent, Failed, Retrying, PermanentFail];
}
