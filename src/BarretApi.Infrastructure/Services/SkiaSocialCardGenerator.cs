using System.Globalization;
using BarretApi.Core.Interfaces;
using BarretApi.Core.Models;
using SkiaSharp;

namespace BarretApi.Infrastructure.Services;

public sealed class SkiaSocialCardGenerator : ISocialCardGenerator
{
	private const int Width = 1200;
	private const int Height = 630;
	private const int Margin = 72;
	private static readonly SKColor Ink = new(15, 33, 49);
	private static readonly SKColor Paper = new(255, 248, 232);
	private static readonly SKColor Teal = new(0, 115, 111);
	private static readonly SKColor Mint = new(95, 233, 205);
	private static readonly SKColor Coral = new(255, 129, 95);

	public ImageData Generate(SocialCardCommand command)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(command.Text);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(command.Text.Length, SocialCardCommand.TextLimit);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(command.Attribution?.Length ?? 0, SocialCardCommand.AttributionLimit);
		using var bitmap = new SKBitmap(Width, Height);
		using var canvas = new SKCanvas(bitmap);
		using var bold = LoadFont("Bold");
		using var regular = LoadFont("Regular");
		DrawBackdrop(canvas, command.Quote);
		DrawHeading(canvas, command, bold);
		DrawText(canvas, command.Text, bold, command.Quote ? Ink : Paper);
		DrawFooter(canvas, command, regular);
		using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
		return new ImageData
		{
			FileName = command.Quote ? "quote-card.jpg" : "social-card.jpg",
			ContentType = "image/jpeg",
			Content = encoded.ToArray(),
			AltText = string.IsNullOrWhiteSpace(command.Attribution) ? command.Text : $"{command.Text} — {command.Attribution}"
		};
	}

	private static SKTypeface LoadFont(string weight)
	{
		using var stream = typeof(SkiaSocialCardGenerator).Assembly.GetManifestResourceStream(
			$"BarretApi.Infrastructure.Fonts.JetBrainsMono-{weight}.ttf");
		using var data = SKData.Create(stream!);
		return SKTypeface.FromData(data) ?? throw new InvalidOperationException("Card font unavailable.");
	}

	private static void DrawBackdrop(SKCanvas canvas, bool quote)
	{
		canvas.Clear(quote ? Paper : Ink);
		using var paint = new SKPaint { IsAntialias = true, Color = quote ? Teal : Mint };
		canvas.DrawRect(0, 0, 15, Height, paint);
		canvas.Save();
		canvas.ClipRect(new SKRect(820, 0, Width, 145));
		for (var i = 0; i < 5; i++)
		{
			paint.Color = i % 2 == 0 ? (quote ? Teal : Mint) : (quote ? Paper : Ink);
			canvas.DrawCircle(1120, -65, 203 - 27 * i, paint);
		}
		paint.Color = Coral;
		canvas.DrawCircle(930, 86, 34, paint);
		canvas.Restore();
		paint.Color = (quote ? Ink : Paper).WithAlpha(86);
		canvas.DrawRect(Margin, 518, Width - Margin * 2, 2, paint);
	}

	private static void DrawHeading(SKCanvas canvas, SocialCardCommand command, SKTypeface face)
	{
		using var paint = new SKPaint { Color = command.Quote ? Teal : Mint, IsAntialias = true };
		if (command.Quote)
		{
			using var mark = new SKFont(face, 152);
			canvas.DrawText("“", Margin - 12, 159, SKTextAlign.Left, mark, paint);
			return;
		}
		using var font = new SKFont(face, 26);
		canvas.DrawText((command.Label ?? "Barret Blake").ToUpperInvariant(), Margin, 97, SKTextAlign.Left, font, paint);
	}

	private static void DrawText(SKCanvas canvas, string text, SKTypeface face, SKColor color)
	{
		using var paint = new SKPaint { Color = color, IsAntialias = true };
		using var font = new SKFont(face, 74);
		for (var size = 74; size >= 16; size -= 2)
		{
			font.Size = size;
			var lines = Wrap(text, font);
			var lineHeight = size * 1.18f;
			if (lines.Count * lineHeight > 346)
			{
				continue;
			}
			var baseline = 321 - (lines.Count - 1) * lineHeight / 2 + size * .32f;
			foreach (var line in lines)
			{
				canvas.DrawText(line, Margin, baseline, SKTextAlign.Left, font, paint);
				baseline += lineHeight;
			}
			return;
		}
		throw new ArgumentException("Text is too long to fit the card.", nameof(text));
	}

	private static List<string> Wrap(string text, SKFont font)
	{
		var lines = new List<string>();
		var line = string.Empty;
		const int max = Width - 2 * Margin;
		foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
		{
			var candidate = line.Length == 0 ? word : $"{line} {word}";
			if (font.MeasureText(candidate) <= max)
			{
				line = candidate;
				continue;
			}
			if (line.Length > 0)
			{
				lines.Add(line);
				line = string.Empty;
			}
			var parts = StringInfo.GetTextElementEnumerator(word);
			while (parts.MoveNext())
			{
				var part = parts.GetTextElement();
				if (font.MeasureText(line + part) > max)
				{
					lines.Add(line);
					line = string.Empty;
				}
				line += part;
			}
		}
		lines.Add(line);
		return lines;
	}

	private static void DrawFooter(SKCanvas canvas, SocialCardCommand command, SKTypeface face)
	{
		using var font = new SKFont(face, 27);
		using var paint = new SKPaint { Color = command.Quote ? Ink : Paper, IsAntialias = true };
		var footer = command.Attribution ?? (command.Quote ? string.Empty : "barretblake.dev");
		while (font.Size > 14 && font.MeasureText(footer) > 930)
		{
			font.Size -= 1;
		}
		canvas.DrawText(footer, Margin, 585, SKTextAlign.Left, font, paint);
		paint.Color = command.Quote ? Teal : Mint;
		for (var i = 0; i < 3; i++)
		{
			canvas.DrawRect(1060 + 25 * i, 560, 13, 26, paint);
		}
	}
}
