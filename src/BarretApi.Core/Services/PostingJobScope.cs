using BarretApi.Core.Models;

namespace BarretApi.Core.Services;

// The dispatcher and posting services are singletons. Keep metadata local to the
// current async execution, including nested work, without retaining job arguments.
internal sealed class PostingJobScope : IDisposable
{
	private static readonly AsyncLocal<PostingJobDetails?> Active = new();
	private readonly PostingJobDetails? _previous = Active.Value;

	public static PostingJobDetails? Current => Active.Value;

	public PostingJobScope(JobExecutionContext context, JobTriggerType trigger, int attempt)
	{
		Active.Value = new PostingJobDetails(context.JobName, context.RunId, trigger.ToString(), attempt);
	}

	public void Dispose()
	{
		Active.Value = _previous;
	}
}
