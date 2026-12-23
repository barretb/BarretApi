using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

// The dispatcher and posting services are singletons. Keep metadata local to the
// current async execution, including nested work, without retaining job arguments.
internal sealed class PostingJobScope : IDisposable
{
	private static readonly AsyncLocal<PostingJobScope?> Active = new();
	private readonly PostingJobScope? _previous = Active.Value;
	private readonly Func<int, CancellationToken, Task> _delay;
	private readonly Func<CancellationToken, Task> _reserve;
	private readonly JobRunRecord _run;
	private readonly PublishingGate? _gate;
	private PublicationReservation? _reservation;
	public PublishingTemplate? Template { get; set; }
	public bool MorePending { get; private set; }

	public static PostingJobScope? Current => Active.Value;
	public PostingJobDetails Details { get; }
	public AutomatedPostFailures Failures { get; } = new();
	public int MaxAttempts { get; }
	public bool PublishingStarted { get; private set; }

	public PostingJobScope(JobRunRecord run, int maxAttempts, Func<int, CancellationToken, Task> delay,
		Func<CancellationToken, Task> reserve, PublishingGate? gate = null)
	{
		_run = run;
		Details = new PostingJobDetails(run.JobName, run.RunId, run.TriggerType.ToString(), run.AttemptCount);
		MaxAttempts = maxAttempts;
		_delay = delay;
		_reserve = reserve;
		_gate = gate;
		Active.Value = this;
	}

	public async Task BeginPublishingAsync(CancellationToken ct)
	{
		if (_reservation is null)
		{
			await TryBeginAsync(null, null, false, ct);
		}
	}

	public async Task<bool> TryBeginAsync(string? url, string? origin, bool reminder, CancellationToken ct)
	{
		if (_gate is not null)
		{
			try
			{
				_reservation = await _gate.ReserveAsync(url, origin, reminder, ct);
			}
			catch (PublishingHeldException) when (PublishingStarted)
			{
				MorePending = true;
				return false;
			}
			if (_reservation is null)
			{
				return false;
			}
		}
		if (!PublishingStarted)
		{
			try
			{
				await _reserve(ct);
				PublishingStarted = true;
			}
			catch
			{
				await FinishAsync(false);
				throw;
			}
		}
		return true;
	}

	public async Task FinishAsync(bool keep)
	{
		var slot = _reservation;
		_reservation = null;
		if (slot is not null && !keep)
		{
			await _gate!.ReleaseAsync(slot);
		}
	}

	public async Task WaitForRetryAsync(int attempt, CancellationToken ct)
	{
		await _delay(attempt, ct);
		ct.ThrowIfCancellationRequested();
		// A feed run can contain multiple independent publications.
		_run.AttemptCount = Math.Max(_run.AttemptCount, attempt + 1);
	}

	public void Dispose()
	{
		Active.Value = _previous;
	}
}
