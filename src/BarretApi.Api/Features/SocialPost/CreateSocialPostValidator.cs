using FastEndpoints;
using FluentValidation;

namespace BarretApi.Api.Features.SocialPost;

public sealed class CreateSocialPostValidator : Validator<CreateSocialPostRequest>
{
    public CreateSocialPostValidator()
    {
		RuleFor(r => r).Custom((req, context) =>
		{
			if (req.TemplateName is not null && req.Content is not null)
			{
				context.AddFailure("Supply templateName or content, not both.");
			}
			if (req.Content?.Validate() is { } error)
			{
				context.AddFailure(error);
			}
			if (req.ScheduledFor.HasValue && (req.Content is not null || req.TemplateName is not null))
			{
				context.AddFailure("Templates are supported on immediate posts and recurring jobs.");
			}
		});
        RuleFor(x => x.Text)
            .NotEmpty()
            .When(x => x.Images is not { Count: > 0 } && string.IsNullOrWhiteSpace(x.Card?.Text))
            .WithMessage("Text is required when no images are provided.");

        When(x => x.Card is not null, () =>
        {
            RuleFor(x => x.Images).Must(images => images is not { Count: > 0 })
                .WithMessage("Choose either a generated card or image attachments.");
            RuleFor(x => x.Card!).SetValidator(new SocialCardRules());
            RuleFor(x => x.Text).NotEmpty().MaximumLength(Core.Models.SocialCardCommand.TextLimit)
                .When(x => string.IsNullOrWhiteSpace(x.Card?.Text))
                .WithMessage("Supply a shorter card.text for long captions.");
        });

        RuleFor(x => x.Text)
            .MaximumLength(10_000)
            .When(x => !string.IsNullOrEmpty(x.Text))
            .WithMessage("Text must not exceed 10,000 characters.");

        RuleFor(x => x.Platforms)
            .Must(platforms => platforms!.All(p =>
                p.Equals("bluesky", StringComparison.OrdinalIgnoreCase) ||
                p.Equals("mastodon", StringComparison.OrdinalIgnoreCase) ||
                p.Equals("linkedin", StringComparison.OrdinalIgnoreCase)))
            .When(x => x.Platforms is not null && x.Platforms.Count > 0)
            .WithMessage("Platforms must be 'bluesky', 'mastodon', or 'linkedin'.");

        RuleForEach(x => x.Images)
            .ChildRules(image =>
            {
                image.RuleFor(i => i.Url)
                    .NotEmpty()
                    .WithMessage("Image URL is required.");

                image.RuleFor(i => i.Url)
                    .Must(BeAValidAbsoluteHttpUrl!)
                    .When(i => !string.IsNullOrWhiteSpace(i.Url))
                    .WithMessage("Image URL must be a valid absolute HTTP or HTTPS URL.");

                image.RuleFor(i => i.AltText)
                    .NotEmpty()
                    .WithMessage("Alt text is required for every image.")
                    .Must(alt => !string.IsNullOrWhiteSpace(alt))
                    .WithMessage("Alt text must not be blank or whitespace.")
                    .MaximumLength(1_500)
                    .WithMessage("Alt text must not exceed 1,500 characters.");
            })
            .When(x => x.Images is not null && x.Images.Count > 0);

        RuleFor(x => x.Images)
            .Must(images => images!.Count <= 4)
            .When(x => x.Images is not null)
            .WithMessage("Maximum of 4 images allowed.");

        RuleForEach(x => x.Hashtags)
            .MaximumLength(100)
            .WithMessage("Each hashtag must not exceed 100 characters.")
            .Must(tag => !tag.Contains(' '))
            .WithMessage("Hashtags must not contain spaces.")
            .When(x => x.Hashtags is not null && x.Hashtags.Count > 0);

        RuleFor(x => x.ScheduledFor)
            .Must(scheduledFor => scheduledFor > DateTimeOffset.UtcNow)
            .When(x => x.ScheduledFor.HasValue)
            .WithMessage("ScheduledFor must be in the future.");
    }

    private static bool BeAValidAbsoluteHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
