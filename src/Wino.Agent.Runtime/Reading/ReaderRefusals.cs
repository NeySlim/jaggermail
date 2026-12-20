namespace Wino.Agent.Runtime.Reading;

/// <summary>Refusal reasons a reader on the device may give besides the contract's <c>AssistantRefusalReasons</c>.</summary>
public static class ReaderRefusals
{
    /// <summary>The answer named a recipient the user did not write: nothing is planned rather than a mail to someone the user never named.</summary>
    public const string RecipientNotFound = "recipientNotFound";
}
