namespace BarretApi.Api.UnitTests;

// Starting a FastEndpoints test host changes process-wide serializer and
// validation settings. Keep hosts separate from each other and validator tests.
[CollectionDefinition(DisableParallelization = true)]
public sealed class FastEndpointsCollection;
