using System.Text.Json;

namespace Reservely.ArchitectureTests;

public sealed class TrackedConfigurationTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Theory]
    [InlineData("Auth")]
    [InlineData("Inventory")]
    [InlineData("Reservation")]
    [InlineData("Search")]
    [InlineData("Notification")]
    public void Settings_DoNotContainDatabaseOrJwtSecrets(string owner)
    {
        var path = Path.Combine(
            RepositoryRoot,
            "Backend",
            "Services", owner, owner == "Notification" ? "Reservely.Notification.Worker" : $"Reservely.{owner}.Api",
            "appsettings.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        var root = document.RootElement;
        Assert.False(
            root.TryGetProperty("ConnectionStrings", out var connectionStrings) &&
            connectionStrings.TryGetProperty("ReservelyDB", out _));
        if (owner == "Notification")
        {
            Assert.False(root.TryGetProperty("Messaging", out _));
            Assert.False(root.GetProperty("Notification").GetProperty("Enabled").GetBoolean());
        }
        Assert.False(
            root.TryGetProperty("Jwt", out var jwt) &&
            jwt.TryGetProperty("Secret", out _));
    }

    [Fact]
    public void DeploymentChecksApiReadinessAndKeepsStoragePrivate()
    {
        var path = Path.Combine(RepositoryRoot, "deploy", "compose.yaml");
        Assert.True(File.Exists(path));
        var deployment = File.ReadAllText(path);
        Assert.Contains("ports: !reset []", GetServiceBlock(deployment, "sqlserver"));
        foreach (var name in new[] { "gateway", "auth", "inventory", "reservation", "search", "search-secondary" })
            Assert.Contains("--probe-ready", GetServiceBlock(deployment, name));
        foreach (var name in new[] { "collector", "prometheus", "tempo" })
            Assert.DoesNotContain("ports:", GetServiceBlock(deployment, name));
        Assert.Contains("127.0.0.1:", GetServiceBlock(deployment, "grafana"));
        Assert.Contains("Gateway__SearchReplicas__0: http://search-secondary:8080", deployment);
    }

    [Fact]
    public void TelemetryEndpointIsOptionalAndOnlyPassedToBackendHosts()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "compose.yml"));
        const string setting = "Telemetry__Endpoint: ${TELEMETRY_ENDPOINT:-}";
        string[] hosts = ["auth", "inventory", "reservation", "gateway", "search", "search-projector",
            "search-rebuild", "notification"];
        Assert.Equal(hosts.Length, compose.Split("Telemetry__Endpoint:").Length - 1);
        foreach (var host in hosts)
            Assert.Contains(setting, GetServiceBlock(compose, host));
    }

    [Fact]
    public void Compose_UsesEnvironmentSubstitutionForDatabasePassword()
    {
        var path = Path.Combine(
            RepositoryRoot,
            "compose.yml");
        var compose = File.ReadAllText(path);
        var passwordLine = compose.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.TrimStart().StartsWith("MSSQL_SA_PASSWORD:", StringComparison.Ordinal));
        var configuredValue = passwordLine.Split(':', 2)[1].Trim();

        Assert.Contains("${MSSQL_SA_PASSWORD:?", compose, StringComparison.Ordinal);
        Assert.StartsWith("${MSSQL_SA_PASSWORD:?", configuredValue, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentExample_ContainsPlaceholdersOnly()
    {
        var path = Path.Combine(
            RepositoryRoot,
            ".env.example");
        var values = File.ReadAllLines(path)
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);

        Assert.Contains("MSSQL_SA_PASSWORD", values.Keys);
        Assert.DoesNotContain("JWT_SECRET", values.Keys);
        Assert.Contains("NEXT_PUBLIC_API_BASE_URL", values.Keys);
        Assert.Contains("replace", values["MSSQL_SA_PASSWORD"], StringComparison.OrdinalIgnoreCase);
        foreach (var name in new[] { "AUTH_DB_PASSWORD", "BACKEND_DB_PASSWORD", "AUTH_KEYS_DIR",
            "NOTIFICATION_DB_PASSWORD", "NOTIFICATION_AMQP_PASSWORD",
            "INVENTORY_DB_PASSWORD", "INVENTORY_RESERVATION_KEY", "INVENTORY_EXPORT_KEY" })
            Assert.Contains("replace", values[name], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("http://localhost:5000/api", values["NEXT_PUBLIC_API_BASE_URL"]);
    }

    [Fact]
    public void Compose_ExposesOnlyGatewayAsPublicApi()
    {
        var path = Path.Combine(RepositoryRoot, "compose.yml");
        var compose = File.ReadAllText(path);
        var gateway = GetServiceBlock(compose, "gateway");
        var backend = GetServiceBlock(compose, "reservation");
        var auth = GetServiceBlock(compose, "auth");
        var inventory = GetServiceBlock(compose, "inventory");
        Assert.DoesNotContain("ports:", inventory);
        Assert.Contains("Gateway__InventoryBaseAddress: http://inventory:8080", gateway);
        Assert.Contains("Inventory__BaseAddress: http://inventory:8080", backend);
        Assert.Contains("User Id=reservely_inventory", inventory);
        Assert.DoesNotContain("INVENTORY_EXPORT_KEY", backend);
        Assert.DoesNotContain("INVENTORY_RESERVATION_KEY", gateway);
        Assert.DoesNotContain("ports:", auth);
        Assert.Contains("Jwt__PrivateKeyPath:", auth);
        Assert.DoesNotContain("JWT_SECRET", compose);
        foreach (var consumer in new[] { gateway, backend, inventory })
        {
            Assert.Contains("Jwt__AuthBaseAddress: http://auth:8080", consumer);
            Assert.DoesNotContain("PrivateKey", consumer);
        }
        foreach (var host in new[] { auth, backend, inventory })
        {
            Assert.DoesNotContain("MSSQL_SA_PASSWORD", host);
            Assert.Contains("condition: service_completed_successfully", host);
        }
        var frontend = GetServiceBlock(compose, "frontend");

        Assert.Contains("- \"5000:8080\"", gateway, StringComparison.Ordinal);
        Assert.Contains(
            "Gateway__ReservationBaseAddress: http://reservation:8080",
            gateway,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ports:", backend, StringComparison.Ordinal);
        Assert.Contains("expose:", backend, StringComparison.Ordinal);
        Assert.Contains(
            "INTERNAL_API_BASE_URL: http://gateway:8080/api",
            frontend,
            StringComparison.Ordinal);
        Assert.Contains("gateway:", frontend, StringComparison.Ordinal);
    }

    [Fact]
    public void Ci_PreservesAReportForEveryBackendTestProject()
    {
        var path = Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml");
        var workflow = File.ReadAllText(path);

        Assert.Contains("--logger trx", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("LogFileName=", workflow, StringComparison.Ordinal);
        Assert.Contains(
            "find TestResults -type f -name '*.trx'",
            workflow,
            StringComparison.Ordinal);
        Assert.Contains("test \"$report_count\" -eq 8", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void ServicePermissions_AreCredentialFreeAndSchemaScoped()
    {
        var path = Path.Combine(
            RepositoryRoot,
            "deploy",
            "sql",
            "service-permissions.sql");
        var script = File.ReadAllText(path);

        Assert.DoesNotContain("PASSWORD", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE LOGIN", script, StringComparison.OrdinalIgnoreCase);
        var identityCheck = script.IndexOf("COUNT(DISTINCT principal_id)", StringComparison.Ordinal);
        var firstGrant = script.IndexOf("GRANT ", StringComparison.OrdinalIgnoreCase);
        Assert.True(identityCheck >= 0 && identityCheck < firstGrant,
            "Reject shared SQL principals before granting access to any schema.");
        var check = script[identityCheck..firstGrant];
        foreach (var owner in new[] { "Auth", "Inventory", "Reservation", "Notification" })
            Assert.Contains($"USER_ID(N'$({owner}User)')", check, StringComparison.Ordinal);
        Assert.Contains("<> 4", check, StringComparison.Ordinal);
        Assert.Contains("THROW", check, StringComparison.Ordinal);
        Assert.Contains("$(AuthUser)", script, StringComparison.Ordinal);
        Assert.Contains("$(InventoryUser)", script, StringComparison.Ordinal);
        Assert.Contains("$(ReservationUser)", script, StringComparison.Ordinal);
        Assert.Contains("CREATE SCHEMA [auth]", script, StringComparison.Ordinal);
        Assert.Contains("CREATE SCHEMA [inventory]", script, StringComparison.Ordinal);
        Assert.Contains("CREATE SCHEMA [reservation]", script, StringComparison.Ordinal);
        Assert.Contains("GRANT CREATE TABLE TO [$(AuthUser)]", script, StringComparison.Ordinal);
        Assert.Contains("GRANT CREATE TABLE TO [$(InventoryUser)]", script, StringComparison.Ordinal);
        Assert.Contains("GRANT CREATE TABLE TO [$(ReservationUser)]", script, StringComparison.Ordinal);
        Assert.Contains("GRANT ALTER ON SCHEMA::[auth] TO [$(AuthUser)]", script, StringComparison.Ordinal);
        Assert.Contains(
            "GRANT ALTER ON SCHEMA::[inventory] TO [$(InventoryUser)]",
            script,
            StringComparison.Ordinal);
        Assert.Contains(
            "GRANT ALTER ON SCHEMA::[reservation] TO [$(ReservationUser)]",
            script,
            StringComparison.Ordinal);
        Assert.Contains("SCHEMA::[auth] TO [$(AuthUser)]", script, StringComparison.Ordinal);
        Assert.Contains(
            "SCHEMA::[inventory] TO [$(InventoryUser)]",
            script,
            StringComparison.Ordinal);
        Assert.Contains(
            "SCHEMA::[reservation] TO [$(ReservationUser)]",
            script,
            StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[inventory] TO [$(AuthUser)]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[reservation] TO [$(AuthUser)]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[auth] TO [$(InventoryUser)]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[reservation] TO [$(InventoryUser)]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[auth] TO [$(ReservationUser)]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SCHEMA::[inventory] TO [$(ReservationUser)]", script, StringComparison.Ordinal);
    }

    [Fact]
    public void OwnerMigrationDocumentation_RequiresExplicitTargetConnection()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "operations.md"));

        Assert.Contains(
            "RESERVELY_DESIGN_TIME_CONNECTION_STRING",
            guide,
            StringComparison.Ordinal);
        Assert.Equal(
            3,
            guide.Split(
                "--connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING",
                StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void SearchRolesArePrivateAndCredentialsAreScoped()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "compose.yml"));
        foreach (var service in new[] { "search", "search-projector", "search-rebuild", "elasticsearch", "redis" })
        {
            var host = GetServiceBlock(compose, service);
            Assert.DoesNotContain("ports:", host);
            Assert.DoesNotContain("ConnectionStrings", host);
            Assert.DoesNotContain("SQL", host);
            if (service != "search-rebuild")
            {
                Assert.DoesNotContain("Inventory__", host);
                Assert.DoesNotContain("QuarantineUri", host);
            }
        }
        var api = GetServiceBlock(compose, "search");
        Assert.DoesNotContain("Messaging__", api);
        Assert.DoesNotContain("AMQP", api);
        Assert.Contains("SEARCH_API_KEY", api);
        Assert.Contains("SEARCH_PROJECTOR_KEY", GetServiceBlock(compose, "search-projector"));
        Assert.Contains("SEARCH_REBUILD_KEY", GetServiceBlock(compose, "search-rebuild"));
    }

    [Fact]
    public void NotificationIsPrivateAndOptIn()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "compose.yml"));
        var host = GetServiceBlock(compose, "notification");
        Assert.DoesNotContain("ports:", host);
        Assert.Contains("profiles: [\"notification\"]", host);
        Assert.Contains("Notification__Enabled: ${NOTIFICATION_ENABLED:-false}", host);
        Assert.Contains("Notification__ActivationUtc: ${NOTIFICATION_ACTIVATION_UTC:-}", host);
        Assert.Contains("User Id=reservely_notification", host);
        Assert.Contains("Password=${NOTIFICATION_DB_PASSWORD}", host);
        Assert.Contains("amqp://notification_reader:${NOTIFICATION_AMQP_PASSWORD}@", host);
        foreach (var forbidden in new[] { "RABBITMQ_DEFAULT", "MSSQL_SA", "SEARCH_", "INVENTORY_", "RESERVATION_", "BACKEND_", "AUTH_" })
            Assert.DoesNotContain(forbidden, host);
        Assert.Contains("${RESERVATION_DISPATCH_ENABLED:-false}", GetServiceBlock(compose, "reservation"));
        Assert.Contains("${INVENTORY_DISPATCH_ENABLED:-false}", GetServiceBlock(compose, "inventory"));
        var example = File.ReadAllLines(Path.Combine(RepositoryRoot, ".env.example"));
        Assert.Contains("NOTIFICATION_ENABLED=false", example);
        Assert.Contains("NOTIFICATION_ACTIVATION_UTC=", example);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "rabbitmq", "definitions.json")));
        Assert.Equal(4, manifest.RootElement.GetProperty("queues").GetArrayLength());
    }

    [Fact]
    public void NotificationGrantsStayWithinSchema()
    {
        var grants = File.ReadAllText(Path.Combine(RepositoryRoot, "deploy", "sql", "service-permissions.sql"));
        Assert.Contains("GRANT CREATE TABLE TO [$(NotificationUser)]", grants);
        Assert.Contains("GRANT ALTER ON SCHEMA::[notification] TO [$(NotificationUser)]", grants);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON SCHEMA::[notification] TO [$(NotificationUser)]", grants);
        foreach (var line in grants.Split('\n').Where(line => line.Contains("ON SCHEMA::")))
            Assert.Equal(line.Contains("[notification]"), line.Contains("$(NotificationUser)"));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) &&
                Directory.Exists(Path.Combine(directory.FullName, "Backend")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    private static string GetServiceBlock(string compose, string serviceName)
    {
        var lines = compose.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var serviceStart = Array.FindIndex(
            lines,
            line => line.Equals($"  {serviceName}:", StringComparison.Ordinal));
        Assert.True(serviceStart >= 0, $"Compose service '{serviceName}' was not found.");

        var block = lines
            .Skip(serviceStart)
            .TakeWhile((line, index) =>
                index == 0 || line.StartsWith("    ", StringComparison.Ordinal))
            .ToArray();

        return string.Join(Environment.NewLine, block);
    }

    [Fact]
    public void MessagingIsPrivateAndBrokerTestsAreRequired()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot, "compose.yml"));
        var workflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml"));
        Assert.DoesNotContain("ports:", GetServiceBlock(compose, "rabbitmq"));
        foreach (var service in new[] { "reservation", "inventory" })
        {
            var host = GetServiceBlock(compose, service);
            Assert.Contains("Messaging__DispatchEnabled:", host);
            Assert.DoesNotContain("RABBITMQ_DEFAULT_PASS", host);
            Assert.DoesNotContain("rabbitmq:", host.Split("depends_on:").Last());
        }
        Assert.Contains("verify-topology.ps1", workflow);
        Assert.Contains("MESSAGING_CI:", workflow);
        Assert.Contains("BrokerRecoveryTests.OutageDrainsAfterRestart", workflow);
        Assert.Contains("SqlInboxRaceTests.DuplicateInboxRace", workflow);
    }
}
