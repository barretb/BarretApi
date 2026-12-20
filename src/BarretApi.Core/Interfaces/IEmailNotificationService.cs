using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface IEmailNotificationService
{
    Task<EmailDeliveryStatus> SendPostFailureNotificationAsync(
        string postType,
        FailureEmailDetails errorDetails,
        IDictionary<string, string>? additionalContext = null,
        CancellationToken cancellationToken = default);
}
