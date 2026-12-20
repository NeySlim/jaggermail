#nullable enable

namespace Wino.Mail.ViewModels.Common.Data;

/// <summary>An entry of the monthly ceiling choice for automatic sorting. <see cref="Limit"/> is null for "No limit".</summary>
public sealed record MailSortingLimitChoice(int? Limit, string Text)
{
    public override string ToString() => Text;
}
