using System.Globalization;
using Cronos;

namespace BarretApi.Core.Services;

/// <summary>
/// A cron or calendar-day schedule bound to a time zone. Wrapping Cronos keeps the
/// time zone and DST rules in one testable place.
/// </summary>
public sealed class CronSchedule
{
	private readonly CronExpression _expression;
	private readonly TimeZoneInfo _timeZone;
	private readonly DayInterval? _interval;

	private CronSchedule(CronExpression expression, TimeZoneInfo timeZone, DayInterval? interval)
	{
		_expression = expression;
		_timeZone = timeZone;
		_interval = interval;
	}

	private sealed record DayInterval(DateTime Start, int Days)
	{
		public static DayInterval? Parse(string[] fields)
		{
			if (fields is not ["@every", var period, "from", var start] ||
				!period.EndsWith('d') ||
				!int.TryParse(period.AsSpan(0, period.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var days) ||
				days is < 1 or > 366 ||
				// .NET 11 normalizes 24:00 to the following day, shifting the interval anchor.
				start.EndsWith("T24:00", StringComparison.Ordinal) ||
				!DateTime.TryParseExact(start, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
			{
				return null;
			}

			return new DayInterval(local, days);
		}
	}

	public static bool TryParse(
		string expression,
		string timeZoneId,
		out CronSchedule? schedule,
		out string? error)
	{
		var result = TryParse(expression, timeZoneId, out schedule, out var cronError, out var timeZoneError);
		error = cronError ?? timeZoneError;
		return result;
	}

	/// <summary>
	/// As <see cref="TryParse(string, string, out CronSchedule?, out string?)"/>, but reports
	/// the cron and time zone failures separately so callers can attribute the error to the
	/// right field instead of guessing from a combined message.
	/// </summary>
	public static bool TryParse(
		string expression,
		string timeZoneId,
		out CronSchedule? schedule,
		out string? cronError,
		out string? timeZoneError)
	{
		schedule = null;
		cronError = null;
		timeZoneError = null;

		if (string.IsNullOrWhiteSpace(expression))
		{
			cronError = "Cron expression is required.";
			return false;
		}

		var trimmed = expression.Trim();
		var fields = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		DayInterval? interval = null;
		if (fields[0] == "@every")
		{
			interval = DayInterval.Parse(fields);
			if (interval is null)
			{
				cronError = "Use '@every Nd from yyyy-MM-ddTHH:mm' with 1 to 366 calendar days and a local start time.";
				return false;
			}

			trimmed = FormattableString.Invariant($"{interval.Start.Minute} {interval.Start.Hour} * * *");
		}

		var format = fields.Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard;

		CronExpression parsed;
		try
		{
			parsed = CronExpression.Parse(trimmed, format);
		}
		catch (CronFormatException ex)
		{
			cronError = $"Cron expression is not valid: {ex.Message}";
			return false;
		}

		TimeZoneInfo timeZone;
		if (string.IsNullOrWhiteSpace(timeZoneId))
		{
			timeZone = TimeZoneInfo.Utc;
		}
		else
		{
			try
			{
				timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
			}
			catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
			{
				timeZoneError = $"Unknown time zone '{timeZoneId}'.";
				return false;
			}
		}

		schedule = new CronSchedule(parsed, timeZone, interval);
		return true;
	}

	/// <summary>
	/// The first occurrence strictly after <paramref name="afterUtc"/>, expressed in UTC.
	/// Returns null when the expression has no further occurrences.
	/// </summary>
	public DateTimeOffset? GetNextOccurrence(DateTimeOffset afterUtc)
	{
		var cursor = afterUtc.ToUniversalTime();
		if (_interval is null)
		{
			return _expression.GetNextOccurrence(cursor, _timeZone, inclusive: false)?.ToUniversalTime();
		}

		// Skip directly to the day before a future start, allowing for any UTC offset.
		var start = DateOnly.FromDateTime(_interval.Start);
		if (start.DayNumber > DateOnly.FromDateTime(cursor.UtcDateTime).DayNumber + 1)
		{
			cursor = start.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		}

		// Let Cronos handle DST at the daily wall time. Count local dates from the
		// original start so late runs and month boundaries never shift the cadence.
		while (_expression.GetNextOccurrence(cursor, _timeZone, inclusive: false) is { } next)
		{
			var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(next, _timeZone).DateTime);
			var elapsed = date.DayNumber - start.DayNumber;
			if (elapsed >= 0 && elapsed % _interval.Days == 0)
			{
				return next.ToUniversalTime();
			}

			cursor = next.ToUniversalTime();
		}

		return null;
	}
}
