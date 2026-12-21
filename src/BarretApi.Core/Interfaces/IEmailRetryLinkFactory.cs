using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IEmailRetryLinkFactory
{
	string? Create(string historyId, PlatformFailure failure, bool simulation);
	string? CreateLinkedInReconnect();
}
