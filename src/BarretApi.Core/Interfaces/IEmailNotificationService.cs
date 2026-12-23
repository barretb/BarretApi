using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IEmailNotificationService
{
    Task<EmailDeliveryStatus> SendReportAsync(
        string key, Func<CancellationToken, Task<EmailReport>> buildAsync,
        DateTimeOffset? suppressUntilUtc, CancellationToken cancellationToken);

    Task<EmailDeliveryStatus> SendPostFailureNotificationAsync(
        string postType,
        FailureEmailDetails errorDetails,
        IDictionary<string, string>? additionalContext = null,
        CancellationToken cancellationToken = default);
}
