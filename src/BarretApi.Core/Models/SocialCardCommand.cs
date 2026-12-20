namespace BarretApi.Core.Models;

public sealed record SocialCardCommand(string Text, bool Quote = false, string? Attribution = null, string? Label = null)
{
	public const int TextLimit = 320;
	public const int AttributionLimit = 72;
}
