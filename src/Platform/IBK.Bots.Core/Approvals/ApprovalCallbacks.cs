using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// The buttons under a decision card (UI_KIT §3, the <c>ap</c> prefix). Three of them, because there are three
/// honest answers to somebody else's work: yes, not like this, and no. Each carries the approval's id and nothing
/// else — the row says whose decision it is, what it is about and whether it is still open, so a payload somebody
/// kept or forwarded decides nothing (SECURITY §4).
/// </summary>
public static class ApprovalCallbacks
{
    public const string Prefix = CallbackPrefixes.Approvals;

    /// <summary>✅ — approve the whole subject as submitted.</summary>
    public const string ApproveAction = "ok";

    /// <summary>✏️ — accept it, but not like this: opens the module's correction flow.</summary>
    public const string CorrectAction = "fix";

    /// <summary>❌ — refuse it; Core asks for the reason before anything is written.</summary>
    public const string RejectAction = "no";

    public static string Approve(long approvalId) => CallbackData.Render(Prefix, ApproveAction, approvalId);

    public static string Correct(long approvalId) => CallbackData.Render(Prefix, CorrectAction, approvalId);

    public static string Reject(long approvalId) => CallbackData.Render(Prefix, RejectAction, approvalId);
}
