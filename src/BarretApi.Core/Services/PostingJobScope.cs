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

	public static PostingJobScope? Current => Active.Value;
	public PostingJobDetails Details { get; }
	public AutomatedPostFailures Failures { get; } = new();
	public int MaxAttempts { get; }
	public bool PublishingStarted { get; private set; }

	public PostingJobScope(JobRunRecord run, int maxAttempts, Func<int, CancellationToken, Task> delay,
		Func<CancellationToken, Task> reserve)
	{
		_run = run;
		Details = new PostingJobDetails(run.JobName, run.RunId, run.TriggerType.ToString(), run.AttemptCount);
		MaxAttempts = maxAttempts;
		_delay = delay;
		_reserve = reserve;
		Active.Value = this;
	}

	public async Task BeginPublishingAsync(CancellationToken ct)
	{
		if (!PublishingStarted)
		{
			await _reserve(ct);
			PublishingStarted = true;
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
