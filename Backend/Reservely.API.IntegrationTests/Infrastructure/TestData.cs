namespace Reservely.API.IntegrationTests.Infrastructure;

internal static class TestData
{
    internal static string UniqueEmail(string prefix = "user") =>
        $"{prefix}-{Guid.NewGuid():N}@example.test";
}
