using Azure;
using Azure.Data.Tables;
using BarretApi.Infrastructure.GitHub;
using BarretApi.Infrastructure.UnitTests.TestSupport;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace BarretApi.Infrastructure.UnitTests.GitHub;

public sealed class AzureTableGitHubReleaseClaims_TryClaimAsync_Tests
{
	private readonly TableClient _table = Substitute.For<TableClient>();

	[Fact]
	public async Task UsesSameAtomicKey_GivenDifferentCasing()
	{
		var claims = new AzureTableGitHubReleaseClaims(_table);
		_table.AddEntityAsync(Arg.Any<TableEntity>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult<Response>(new FakeResponse()), Task.FromException<Response>(new RequestFailedException(409, "exists")));

		(await claims.TryClaimAsync("Example/Demo", 24, default)).ShouldBeTrue();
		(await claims.TryClaimAsync("example/demo", 24, default)).ShouldBeFalse();

		await _table.Received(2).AddEntityAsync(Arg.Is<TableEntity>(row => row != null &&
			row.PartitionKey == "example:demo" && row.RowKey == "24"), Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task PropagatesOutage_GivenFailedInsert()
	{
		_table.AddEntityAsync(Arg.Any<TableEntity>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new RequestFailedException(503, "offline"));

		await Should.ThrowAsync<RequestFailedException>(() =>
			new AzureTableGitHubReleaseClaims(_table).TryClaimAsync("example/demo", 24, default));
	}

	[Fact]
	public async Task ReadsRepositoryPartition_GivenPreviouslyClaimedReleases()
	{
		var rows = Page<TableEntity>.FromValues([new TableEntity("example:demo", "42")], null, new FakeResponse());
		_table.QueryAsync<TableEntity>(Arg.Is<string>(filter => filter == "PartitionKey eq 'example:demo'"),
			select: Arg.Any<IEnumerable<string>>(), cancellationToken: Arg.Any<CancellationToken>())
			.Returns(AsyncPageable<TableEntity>.FromPages([rows]));

		var claimed = await new AzureTableGitHubReleaseClaims(_table).GetClaimedAsync("Example/Demo", default);

		claimed.Single().ShouldBe(42);
	}
}
