using System.Net;
using System.Net.Mail;
using BarretApi.Core.Configuration;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BarretApi.Infrastructure.Services;

public sealed class SmtpEmailNotificationService(
    IOptions<EmailOptions> options,
    IEmailRateLimiter emailRateLimiter,
    IEmailRetryLinkFactory links,
    ILogger<SmtpEmailNotificationService> logger) : IEmailNotificationService
{
    private readonly EmailOptions _options = options.Value;
    private readonly IEmailRateLimiter _emailRateLimiter = emailRateLimiter;
    private readonly IEmailRetryLinkFactory _links = links;
    private readonly ILogger<SmtpEmailNotificationService> _logger = logger;

    public Task<EmailDeliveryStatus> SendReportAsync(string key, Func<CancellationToken, Task<EmailReport>> buildAsync,
        DateTimeOffset? suppressUntilUtc, CancellationToken cancellationToken)
    {
        return DeliverAsync(key, async ct => ReportEmailFormatter.CreateMessage(await buildAsync(ct), _links),
            false, suppressUntilUtc, cancellationToken);
    }

    public Task<EmailDeliveryStatus> SendPostFailureNotificationAsync(
        string postType,
        FailureEmailDetails errorDetails,
        IDictionary<string, string>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        return DeliverAsync(postType,
            _ => Task.FromResult(FailureEmailFormatter.CreateMessage(postType, errorDetails, additionalContext, _links)),
            errorDetails.TestNotice is not null, null, cancellationToken);
    }

    private async Task<EmailDeliveryStatus> DeliverAsync(string postType, Func<CancellationToken, Task<MailMessage>> createAsync,
        bool bypassLimit, DateTimeOffset? suppressUntilUtc, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogDebug("Email notifications are disabled, skipping {PostType}", postType);
            return EmailDeliveryStatus.Disabled;
        }

        async Task SendAsync(CancellationToken ct)
        {
            using var smtpClient = new SmtpClient(_options.SmtpHost, _options.SmtpPort)
            {
                EnableSsl = _options.UseSsl,
                Credentials = new NetworkCredential(_options.Username, _options.Password)
            };

            using var message = await createAsync(ct);
            message.From = new MailAddress(_options.FromAddress, _options.FromName);
            message.To.Add(_options.ToAddress);

            await smtpClient.SendMailAsync(message, ct);
        }

        try
        {
            if (bypassLimit)
            {
                await SendAsync(cancellationToken);
            }
            else if (!await _emailRateLimiter.TrySendAsync(postType, SendAsync, cancellationToken, suppressUntilUtc))
            {
                _logger.LogDebug("Suppressed repeat notification for {PostType}", postType);
                return EmailDeliveryStatus.Suppressed;
            }

            _logger.LogInformation("SMTP accepted notification for {PostType}", postType);
            return EmailDeliveryStatus.Accepted;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send email notification for {PostType}",
                postType);
            return EmailDeliveryStatus.Failed;
        }
    }
}
