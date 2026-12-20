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

    public async Task<EmailDeliveryStatus> SendPostFailureNotificationAsync(
        string postType,
        FailureEmailDetails errorDetails,
        IDictionary<string, string>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            _logger.LogDebug("Email notifications are disabled, skipping notification for {PostType} failure", postType);
            return EmailDeliveryStatus.Disabled;
        }

        async Task SendAsync(CancellationToken ct)
        {
            using var smtpClient = new SmtpClient(_options.SmtpHost, _options.SmtpPort)
            {
                EnableSsl = _options.UseSsl,
                Credentials = new NetworkCredential(_options.Username, _options.Password)
            };

            using var message = FailureEmailFormatter.CreateMessage(postType, errorDetails, additionalContext, _links);
            message.From = new MailAddress(_options.FromAddress, _options.FromName);
            message.To.Add(_options.ToAddress);

            await smtpClient.SendMailAsync(message, ct);
        }

        try
        {
            if (errorDetails.TestNotice is not null)
            {
                await SendAsync(cancellationToken);
            }
            else if (!await _emailRateLimiter.TrySendAsync(postType, SendAsync, cancellationToken))
            {
                _logger.LogInformation("Suppressed a repeat failure alert for {PostType} within {Window}", postType, IEmailRateLimiter.Window);
                return EmailDeliveryStatus.Suppressed;
            }

            _logger.LogInformation("SMTP accepted the failure notification for {PostType}", postType);
            return EmailDeliveryStatus.Accepted;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send email notification for {PostType} failure",
                postType);
            return EmailDeliveryStatus.Failed;
        }
    }
}
