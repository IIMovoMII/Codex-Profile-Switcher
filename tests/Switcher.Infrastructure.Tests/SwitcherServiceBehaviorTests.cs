using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Switcher.Core.Abstractions;
using Switcher.Core.Configuration;
using Switcher.Core.Paths;
using Switcher.Core.Profiles;
using Switcher.Core.Switching;
using Switcher.Infrastructure.Configuration;
using Switcher.Infrastructure.Files;
using Switcher.Infrastructure.Models;
using Switcher.Infrastructure.Profiles;
using Switcher.Infrastructure.Security;
using Switcher.Infrastructure.Switching;
using Switcher.Infrastructure.Processes;
using Switcher.Infrastructure.History;

namespace Switcher.Infrastructure.Tests;

public sealed class SwitcherServiceBehaviorTests
{
    [Fact]
    public void Live_api_detection_and_capture_agree_on_path_case_and_active_duplicate()
    {
        using var fixture = new Fixture();
        var first = fixture.Management.AddApi(new AddApiProfile("One", "https://test.invalid/A", "shared"));
        fixture.Management.AddApi(new AddApiProfile("Two", "https://test.invalid/A", "shared"));
        var other = fixture.Management.AddApi(new AddApiProfile("Three", "https://test.invalid/a", "shared"));
        var auth = fixture.Profiles.ReadAuthentication(first, ProfileKind.Api);
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(auth));
        const string url = "https://TEST.invalid/A/";
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes($"model_provider = 'openai'\nopenai_base_url = '{url}'\n"));
        Assert.NotEqual(other.Id, fixture.Service.GetLiveProfile()!.Id);
        Assert.Equal(first.Id, fixture.Management.CaptureCurrent(auth, url, null).Id);
        var preferred = fixture.Management.AddApi(new AddApiProfile("Four", "https://test.invalid/A", "shared"));
        Assert.Equal(preferred.Id, fixture.Management.CaptureCurrent(auth, url, null).Id);
        Assert.Equal(preferred.Id, fixture.Service.GetLiveProfile()!.Id);
        Assert.Equal(4, fixture.Registry.Load().ApiProfiles.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task Normal_switch_uses_native_paginated_history_and_keeps_its_committed_result_if_authentication_fails(bool officialToApi, bool failAuthentication, bool inherited)
    {
        using var history = new PaginatedHistoryBehaviorTests.Fixture();
        if (inherited) InheritedHistoryBehaviorTests.UseInheritedPrefix(history);
        using var fixture = new Fixture(history.Paths, actualHistory: true);
        var officialAuth = CreateOfficialAuth("synthetic-paged-switch");
        var official = fixture.Management.ImportOfficial("Synthetic official", officialAuth);
        var api = fixture.Management.AddApi(new("Synthetic API", "https://synthetic.example.invalid/v1", "synthetic-key"));
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(officialToApi ? officialAuth : "{\"auth_mode\":\"apikey\",\"OPENAI_API_KEY\":\"synthetic-key\"}"));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes(officialToApi
            ? "model_provider = \"openai\"\nmodel = \"personal-model\"\n# keep preference\n"
            : "model_provider = \"openai\"\nopenai_base_url = \"https://synthetic.example.invalid/v1\"\nmodel = \"personal-model\"\n# keep preference\n"));
        var auth = fixture.Files.ReadAllBytes(fixture.Paths.AuthFile); var config = fixture.Files.ReadAllBytes(fixture.Paths.ConfigFile);
        var ui = history.UiSnapshot(); fixture.Runtime.FailVerification = failAuthentication;
        var targetKind = officialToApi ? ProfileKind.Api : ProfileKind.Official; var targetId = officialToApi ? api.Id : official.Id;
        if (failAuthentication)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SwitchAsync(targetKind, targetId));
            Assert.Equal(auth, fixture.Files.ReadAllBytes(fixture.Paths.AuthFile)); Assert.Equal(config, fixture.Files.ReadAllBytes(fixture.Paths.ConfigFile));
        }
        else
        {
            var result = await fixture.Service.SwitchAsync(targetKind, targetId);
            Assert.Equal(targetId, result.TargetProfileId); Assert.True(result.History!.Changed);
            Assert.Contains("personal-model", fixture.Files.ReadAllText(fixture.Paths.ConfigFile)); Assert.Contains("# keep preference", fixture.Files.ReadAllText(fixture.Paths.ConfigFile));
        }
        Assert.Equal(ui, history.UiSnapshot());
        Assert.Equal(File.ReadAllBytes(history.Journal).LongLength, history.Number("SELECT next_rollout_byte_offset FROM thread_history_projection_state WHERE thread_id='synthetic-thread'"));
        Assert.Equal("complete", System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(history.Manifest()))!["status"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(ProfileKind.Api)]
    [InlineData(ProfileKind.Official)]
    public async Task Second_quick_apply_keeps_file_timestamps_including_credentials(ProfileKind kind)
    {
        using var fixture = new Fixture();
        var api = fixture.Management.AddApi(new AddApiProfile("Test", "https://test.invalid", "test-key"));
        var official = fixture.Management.ImportOfficial("Test Account", CreateOfficialAuth("stable"));
        ProfileEntry selected = kind == ProfileKind.Api ? api : official;
        var auth = fixture.Profiles.ReadAuthentication(selected, kind);
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(auth));
        var config = "model_provider = 'openai' # note\n" + (kind == ProfileKind.Api ? "openai_base_url = 'https://test.invalid'\n" : "");
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes(config));
        await fixture.Service.SwitchAsync(kind, selected.Id, quick: true);
        var paths = new[] { fixture.Paths.ConfigFile, fixture.Paths.AuthFile, fixture.Paths.RegistryFile,
            fixture.Profiles.GetCredentialPath(selected) };
        var stamp = new DateTime(2002, 2, 2, 0, 0, 0, DateTimeKind.Utc);
        foreach (var path in paths) File.SetLastWriteTimeUtc(path, stamp);
        await fixture.Service.SwitchAsync(kind, selected.Id, quick: true);
        Assert.All(paths, path => Assert.Equal(stamp, File.GetLastWriteTimeUtc(path)));
    }

    [Fact]
    public async Task Api_to_official_requires_explicit_consent_for_relay_summary()
    {
        using var fixture = new Fixture(actualHistory: true);
        fixture.Management.AddApi(new AddApiProfile("Relay A", "https://relay-a.example", "synthetic-api-key"));
        var official = fixture.Management.ImportOfficial("Official A", CreateOfficialAuth("switch-a"));
        var auth = CreateApiAuth("synthetic-api-key");
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(auth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes("openai_base_url = \"https://relay-a.example\""));
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Paths.CodexHome, "sessions"));
        var path = Path.Combine(folder.FullName, "relay.jsonl");
        const string summary = """
            {"type":"compacted","payload":{"replacement_history":[{"type":"compaction","encrypted_content":"cqs-example"}],"replacement_history_metadata":[{}],"retained_context":{"assistant_messages":[{"phase":"final_answer","complete":true,"text":"answer"}]}}}
            """;
        File.WriteAllText(path, summary);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SwitchAsync(ProfileKind.Official, official.Id));
        Assert.Contains("--convert-compactions", error.Message);
        Assert.Equal(auth, File.ReadAllText(fixture.Paths.AuthFile));
        Assert.Equal(summary, File.ReadAllText(path));
        await fixture.Service.SwitchAsync(ProfileKind.Official, official.Id, confirmCompactions: n => n == 1);
        Assert.DoesNotContain("cqs-example", File.ReadAllText(path));
    }

    [Fact]
    public async Task Api_to_official_switch_removes_api_catalog_and_keeps_unrelated_preferences()
    {
        using var fixture = new Fixture();
        var api = fixture.Management.AddApi(new AddApiProfile("Relay A", "https://relay-a.example", "synthetic-api-key"));
        var official = fixture.Management.ImportOfficial("Official A", CreateOfficialAuth("switch-a"));
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(CreateApiAuth("synthetic-api-key")));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes(
            "# preserve comment\r\nmodel_provider = \"relay\"\r\nopenai_base_url = \"https://relay-a.example\"\r\nmodel_catalog_json = \"C:/manual.json\"\r\nmodel = \"user-choice\"\r\nmodel_reasoning_effort = \"high\"\r\nunknown_setting = 42\r\n"));

        var result = await fixture.Service.SwitchAsync(ProfileKind.Official, official.Id, quick: true);

        Assert.Equal(ProfileKind.Api, result.SourceKind);
        Assert.Equal(ProfileKind.Official, result.TargetKind);
        Assert.Equal(official.Id, result.TargetProfileId);
        Assert.Equal(CreateOfficialAuth("switch-a"), fixture.Files.ReadAllText(fixture.Paths.AuthFile));
        var config = fixture.Files.ReadAllText(fixture.Paths.ConfigFile);
        Assert.Null(fixture.Config.GetTopLevel(config, "openai_base_url"));
        Assert.Null(fixture.Config.GetTopLevel(config, "model_catalog_json"));
        Assert.Contains("# preserve comment", config);
        Assert.Contains("model = \"user-choice\"", config);
        Assert.Contains("model_reasoning_effort = \"high\"", config);
        Assert.Contains("unknown_setting = 42", config);
        Assert.Equal(0, fixture.Catalogs.SyncCount);
        Assert.Equal(api.Id, fixture.Registry.Load().ActiveApiProfileId);
        Assert.Equal(official.Id, fixture.Registry.Load().ActiveOfficialProfileId);
    }

    [Fact]
    public async Task Official_to_api_switch_saves_outgoing_credentials_and_uses_the_selected_manual_catalog()
    {
        using var fixture = new Fixture();
        var officialAuth = CreateOfficialAuth("switch-b");
        var official = fixture.Management.ImportOfficial("Official B", officialAuth);
        var catalogPath = Path.Combine(fixture.Root, "relay models.json");
        fixture.Files.WriteAtomic(catalogPath, "{\"models\":[{\"slug\":\"synthetic-model\"}]}"u8);
        var api = fixture.Management.AddApi(new AddApiProfile("Relay B", "https://relay-b.example", "synthetic-api-key-b", catalogPath));
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(officialAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"openai\"\r\nmodel = \"keep-model\"\r\n"u8);

        var result = await fixture.Service.SwitchAsync(ProfileKind.Api, api.Id, quick: false);

        Assert.Equal(ProfileKind.Official, result.SourceKind);
        Assert.Equal(ProfileKind.Api, result.TargetKind);
        Assert.Equal(api.Id, result.TargetProfileId);
        Assert.Equal(CreateApiAuth("synthetic-api-key-b"), fixture.Files.ReadAllText(fixture.Paths.AuthFile));
        var config = fixture.Files.ReadAllText(fixture.Paths.ConfigFile);
        Assert.Equal("https://relay-b.example", fixture.Config.GetTopLevel(config, "openai_base_url"));
        Assert.Equal(Path.GetFullPath(catalogPath), fixture.Config.GetTopLevel(config, "model_catalog_json"));
        Assert.Contains("model = \"keep-model\"", config);
        Assert.True(result.History?.Prepared);
        Assert.Equal(1, fixture.Catalogs.SyncCount);
        Assert.Equal(officialAuth, fixture.Profiles.ReadAuthentication(official, ProfileKind.Official));
        Assert.Equal(official.Id, fixture.Registry.Load().ActiveOfficialProfileId);
        Assert.Equal(api.Id, fixture.Registry.Load().ActiveApiProfileId);
    }

    [Theory]
    [InlineData(true, "0.169.0", false, true)]
    [InlineData(false, "0.169.0", false, false)]
    [InlineData(true, "0.168.0", false, false)]
    [InlineData(true, "0.169.0", true, false)]
    public async Task Official_to_following_api_refreshes_only_a_verified_prerelease_catalog_during_normal_switch(
        bool sameOwner, string cacheVersion, bool quick, bool expectRefresh)
    {
        using var fixture = new Fixture();
        var officialAuth = CreateOfficialAuth("switch-catalog");
        var official = fixture.Management.ImportOfficial("Official catalog source", officialAuth);
        var api = fixture.Management.AddApi(new AddApiProfile("Following API", "https://relay.example.invalid/v1", "synthetic-api-key",
            ModelCatalogMode: "official", ModelCatalogSourceOfficialId: official.Id));
        var oldSnapshot = "{\"models\":[{\"slug\":\"old-model\"}]}"u8.ToArray();
        var snapshotPath = fixture.Registry.CatalogPath(api);
        fixture.Files.WriteAtomic(snapshotPath, oldSnapshot);
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(officialAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"openai\"\nmodel_reasoning_effort = \"max\"\n"u8);
        using var models = JsonDocument.Parse("""
            [{"slug":"new-model","visibility":"list","unknown":{"value":null}},
             {"slug":"hidden-model","visibility":"hide"}]
            """);
        // Independent models-cache-v1 reference digests for these synthetic accounts and the full version header.
        var identity = sameOwner
            ? "b4b6a67c7f9cec77730a65500a04349aae73e2d80671364fe1997ad47fb905b1"
            : "71b477d4fa5f10e188e50607d80a063caf43179fa65a88fc2bb7f4a67532db59";
        var cache = JsonSerializer.SerializeToUtf8Bytes(new { client_version = cacheVersion, identity, models = models.RootElement });
        fixture.Files.WriteAtomic(fixture.Paths.ModelCacheFile, cache);

        var local = Path.Combine(fixture.Root, "local");
        var desktopPackage = Path.Combine(fixture.Root, "registered package");
        var packaged = Path.Combine(desktopPackage, "app", "resources", "codex.exe");
        var olderCli = Path.Combine(local, "OpenAI", "Codex", "bin", "old-build", "codex.exe");
        fixture.Files.WriteAtomic(packaged, "mock package executable"u8);
        fixture.Files.WriteAtomic(olderCli, "mock old executable"u8);
        var checkedVersions = new List<string>();
        var runner = new VerifyingRunner(request =>
        {
            Assert.Equal(new[] { "--version" }, request.Arguments);
            Assert.Equal(fixture.Paths.CodexHome, request.Environment!["CODEX_HOME"]);
            Assert.Null(request.Environment["CODEX_ACCESS_TOKEN"]);
            checkedVersions.Add(request.FileName);
        }, request => new(0, request.FileName == packaged ? "codex-cli 0.169.0-alpha.11.1\r\n" : "codex-cli 0.167.0-alpha.4.1", "", false));
        var native = new CodexRuntime(runner, fixture.Paths, executableResolver: new(new(local, null, ""), () => [desktopPackage]));
        var catalogs = new ModelCatalogService(fixture.Files, fixture.Paths, fixture.Registry,
            new OfficialCacheSourceVerifier(native.ReadCatalogVersionsAsync), fixture.Executor, fixture.Config);

        var result = await fixture.CreateService(catalogs, actualHistory: true).SwitchAsync(ProfileKind.Api, api.Id, quick: quick);

        Assert.Equal(api.Id, result.TargetProfileId);
        if (quick)
        {
            Assert.Null(result.CatalogSync);
            Assert.Empty(checkedVersions);
        }
        else
        {
            Assert.Equal(expectRefresh, result.CatalogSync!.Succeeded);
            Assert.Equal(expectRefresh ? [packaged] : new[] { packaged, olderCli }, checkedVersions);
        }
        var savedOfficial = fixture.Registry.Load().OfficialProfiles.Single();
        if (expectRefresh)
        {
            using var saved = JsonDocument.Parse(fixture.Files.ReadAllBytes(snapshotPath));
            Assert.Equal("models", Assert.Single(saved.RootElement.EnumerateObject()).Name);
            Assert.True(JsonElement.DeepEquals(models.RootElement, saved.RootElement.GetProperty("models")));
            Assert.Equal(cacheVersion, savedOfficial.ModelCatalogSnapshotClientVersion);
            Assert.Equal(identity, savedOfficial.ModelCatalogSnapshotIdentity);
        }
        else
        {
            Assert.Equal(oldSnapshot, fixture.Files.ReadAllBytes(snapshotPath));
            Assert.Empty(savedOfficial.ModelCatalogSnapshotUpdatedUtc);
        }
        var config = fixture.Files.ReadAllText(fixture.Paths.ConfigFile);
        Assert.Equal(snapshotPath, fixture.Config.GetTopLevel(config, "model_catalog_json"));
        Assert.Equal("max", fixture.Config.GetTopLevel(config, "model_reasoning_effort"));
        Assert.Equal(cache, fixture.Files.ReadAllBytes(fixture.Paths.ModelCacheFile));
        Assert.False(fixture.Files.FileExists(fixture.Paths.TransactionFile));
    }

    [Fact]
    public async Task Official_to_api_switch_saves_latest_live_tokens_instead_of_the_imported_snapshot()
    {
        using var fixture = new Fixture();
        var importedAuth = CreateOfficialAuth("fresh-tokens");
        var official = fixture.Management.ImportOfficial("Official refreshed", importedAuth);
        var api = fixture.Management.AddApi(new AddApiProfile("Relay refreshed", "https://relay-refresh.example", "synthetic-api-key"));
        var currentAuth = JsonNode.Parse(importedAuth)!;
        currentAuth["tokens"]!["access_token"] = "latest-live-access";
        currentAuth["tokens"]!["refresh_token"] = "latest-live-refresh";
        var liveAuth = currentAuth.ToJsonString();
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(liveAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"openai\"\n"u8);

        await fixture.Service.SwitchAsync(ProfileKind.Api, api.Id, quick: true);

        var savedAuth = fixture.Profiles.ReadAuthentication(official, ProfileKind.Official);
        Assert.Equal("latest-live-access", JsonNode.Parse(savedAuth)!["tokens"]!["access_token"]!.GetValue<string>());
        Assert.Equal("latest-live-refresh", JsonNode.Parse(savedAuth)!["tokens"]!["refresh_token"]!.GetValue<string>());
        Assert.NotEqual(importedAuth, savedAuth);
    }

    [Fact]
    public async Task Official_to_official_reapply_keeps_each_synthetic_identity_separate()
    {
        using var fixture = new Fixture();
        var firstAuth = CreateOfficialAuth("same-type-first");
        var first = fixture.Management.ImportOfficial("Official first", firstAuth);
        var secondAuth = CreateOfficialAuth("same-type-second");
        var second = fixture.Management.ImportOfficial("Official second", secondAuth);
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(firstAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"openai\"\nmodel = \"keep-current\"\n"u8);

        var result = await fixture.Service.SwitchAsync(ProfileKind.Official, second.Id, quick: true);

        Assert.True(result.Reapplied);
        Assert.Equal(secondAuth, fixture.Files.ReadAllText(fixture.Paths.AuthFile));
        Assert.Equal(firstAuth, fixture.Profiles.ReadAuthentication(first, ProfileKind.Official));
        Assert.Equal(secondAuth, fixture.Profiles.ReadAuthentication(second, ProfileKind.Official));
        Assert.Equal(second.Id, fixture.Registry.Load().ActiveOfficialProfileId);
        Assert.Contains("model = \"keep-current\"", fixture.Files.ReadAllText(fixture.Paths.ConfigFile));
    }

    [Fact]
    public async Task Same_type_reapply_targets_an_independent_api_profile()
    {
        using var fixture = new Fixture();
        fixture.Management.AddApi(new AddApiProfile("Relay current", "https://current.example", "key-current"));
        var target = fixture.Management.AddApi(new AddApiProfile("Relay target", "https://target.example", "key-target"));
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(CreateApiAuth("key-current")));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"relay\"\nopenai_base_url = \"https://current.example\"\n"u8);

        var result = await fixture.Service.SwitchAsync(ProfileKind.Api, target.Id, quick: true);

        Assert.True(result.Reapplied);
        Assert.Equal("https://target.example", fixture.Config.GetTopLevel(fixture.Files.ReadAllText(fixture.Paths.ConfigFile), "openai_base_url"));
        Assert.Equal(CreateApiAuth("key-target"), fixture.Files.ReadAllText(fixture.Paths.AuthFile));
        Assert.Equal(target.Id, fixture.Registry.Load().ActiveApiProfileId);
        Assert.Null(result.History);
    }

    [Fact]
    public async Task Discovered_desktop_cli_is_used_by_the_actual_post_write_verification_without_a_path_override()
    {
        using var fixture = new Fixture();
        var api = fixture.Management.AddApi(new AddApiProfile("API discovery", "https://discovery.example.invalid", "synthetic-key"));
        var oldAuth = CreateOfficialAuth("discovery");
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(oldAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, "model_provider = \"openai\"\n"u8);
        var local = Path.Combine(fixture.Root, "local");
        var executable = Path.Combine(local, "OpenAI", "Codex", "bin", "current-build", "codex.exe");
        fixture.Files.WriteAtomic(executable, "mock file, never execute"u8);
        var runner = new VerifyingRunner(request =>
        {
            Assert.Equal(executable, request.FileName);
            Assert.Equal(new[] { "login", "status" }, request.Arguments);
            Assert.Equal(fixture.Paths.CodexHome, request.Environment!["CODEX_HOME"]);
            Assert.Equal(CreateApiAuth("synthetic-key"), fixture.Files.ReadAllText(fixture.Paths.AuthFile));
            Assert.Equal("https://discovery.example.invalid", fixture.Config.GetTopLevel(fixture.Files.ReadAllText(fixture.Paths.ConfigFile), "openai_base_url"));
        });
        var runtime = new CodexRuntime(runner, fixture.Paths, executableResolver: new(new(local, Path.Combine(fixture.Root, "roaming"), "")));
        fixture.Runtime.Verification = runtime.VerifyAuthenticationAsync;
        var result = await fixture.Service.SwitchAsync(ProfileKind.Api, api.Id, quick: true);
        Assert.Equal(api.Id, result.TargetProfileId); Assert.Equal(1, runner.Calls);
        Assert.False(fixture.Files.FileExists(fixture.Paths.TransactionFile));
    }

    [Fact]
    public async Task Missing_cli_during_real_runtime_verification_restores_credentials_config_and_registry_pointer()
    {
        using var fixture = new Fixture();
        var old = fixture.Management.AddApi(new AddApiProfile("API old", "https://old.example.invalid", "old-key"));
        var target = fixture.Management.AddApi(new AddApiProfile("API target", "https://target.example.invalid", "target-key"));
        var registry = fixture.Registry.Load(); registry.ActiveApiProfileId = old.Id; fixture.Registry.Save(registry);
        var oldAuth = Encoding.UTF8.GetBytes(CreateApiAuth("old-key"));
        var oldConfig = "# keep\nmodel_provider = \"relay\"\nopenai_base_url = \"https://old.example.invalid\"\nmodel = \"user-choice\"\n"u8.ToArray();
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, oldAuth); fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, oldConfig);
        var runner = new VerifyingRunner(_ => throw new InvalidOperationException("No process may run"));
        var runtime = new CodexRuntime(runner, fixture.Paths, executableResolver: new(new(Path.Combine(fixture.Root, "empty-local"), null, "")));
        fixture.Runtime.Verification = runtime.VerifyAuthenticationAsync;
        await Assert.ThrowsAsync<FileNotFoundException>(() => fixture.Service.SwitchAsync(ProfileKind.Api, target.Id, quick: true));
        Assert.Equal(oldAuth, fixture.Files.ReadAllBytes(fixture.Paths.AuthFile));
        Assert.Equal(oldConfig, fixture.Files.ReadAllBytes(fixture.Paths.ConfigFile));
        Assert.Equal(old.Id, fixture.Registry.Load().ActiveApiProfileId);
        Assert.False(fixture.Files.FileExists(fixture.Paths.TransactionFile)); Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Failed_post_write_verification_restores_auth_and_config()
    {
        using var fixture = new Fixture();
        var api = fixture.Management.AddApi(new AddApiProfile("Relay rollback", "https://rollback.example", "rollback-api-key"));
        var oldAuth = CreateApiAuth("rollback-api-key");
        const string oldConfig = "# original\nmodel_provider = \"relay\"\nopenai_base_url = \"https://rollback.example\"\nunknown_setting = \"keep\"\n";
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, Encoding.UTF8.GetBytes(oldAuth));
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, Encoding.UTF8.GetBytes(oldConfig));
        fixture.Runtime.FailVerification = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SwitchAsync(ProfileKind.Api, api.Id, quick: true));

        Assert.Equal(oldAuth, fixture.Files.ReadAllText(fixture.Paths.AuthFile));
        Assert.Equal(oldConfig, fixture.Files.ReadAllText(fixture.Paths.ConfigFile));
        Assert.False(fixture.Files.FileExists(fixture.Paths.TransactionFile));
    }

    [Theory]
    [InlineData(ProfileKind.Api)]
    [InlineData(ProfileKind.Official)]
    public async Task First_setup_through_normal_flow_needs_no_existing_database_or_history(ProfileKind kind)
    {
        using var fixture = new Fixture();
        var host = Switcher.Infrastructure.ApplicationHost.Create(fixture.Paths);
        var protector = new CurrentUserDpapiProtector(fixture.Paths.CodexHome);
        var vault = new CredentialVault(fixture.Files, protector, host.Registry, fixture.Paths);
        var executor = new AtomicSwitchExecutor(fixture.Files, new SwitchTransactionStore(fixture.Files, protector, fixture.Paths));
        var profiles = new ProfileRepository(host.Registry, vault, fixture.Paths, fixture.Files, executor);
        var service = new SwitcherService(fixture.Paths, fixture.Files, host.OperationLock, executor, profiles,
            new CodexAuthClassifier(), host.Profiles, host.ConfigEditor, fixture.Runtime,
            new Switcher.Infrastructure.CodexAdapters.DesktopStateAdapter(fixture.Files, protector, fixture.Paths),
            host.Catalogs, host.Projects, host.History);
        if (kind == ProfileKind.Api)
        {
            var api = host.Profiles.AddApi(new("First", "https://first.example/v1", "synthetic-key"));
            await service.SwitchAsync(kind, api.Id);
        }
        else
        {
            fixture.Runtime.LoginAuth = CreateOfficialAuth("synthetic-first");
            await service.AddOfficialInteractivelyAsync("First");
        }
        Assert.Equal(kind, new CodexAuthClassifier().Classify(File.ReadAllText(fixture.Paths.AuthFile)));
        Assert.NotNull(service.GetLiveProfile());
        Assert.False(File.Exists(fixture.Paths.ProjectStateDatabase));
    }

    [Fact]
    public async Task First_api_setup_creates_only_isolated_codex_files_and_allows_missing_catalog()
    {
        using var fixture = new Fixture();
        var api = fixture.Management.AddApi(new AddApiProfile("Relay first", "https://first.example", "first-api-key"));

        var result = await fixture.Service.InitializeAsync(ProfileKind.Api, api.Id, quick: true);

        Assert.True(fixture.Files.FileExists(fixture.Paths.AuthFile));
        Assert.True(fixture.Files.FileExists(fixture.Paths.ConfigFile));
        Assert.Contains("模型列表可能不完整", string.Join(" ", result.Notices));
        Assert.Equal(ProfileKind.Api, new CodexAuthClassifier().Classify(fixture.Files.ReadAllText(fixture.Paths.AuthFile)));
        Assert.Equal("https://first.example", fixture.Config.GetTopLevel(fixture.Files.ReadAllText(fixture.Paths.ConfigFile), "openai_base_url"));
        Assert.False(fixture.Files.FileExists(Path.Combine(fixture.Paths.CodexHome, "models_cache.json")));
    }

    [Fact]
    public async Task Cancelled_synthetic_oauth_leaves_live_auth_and_config_byte_identical()
    {
        using var fixture = new Fixture();
        fixture.Management.AddApi(new AddApiProfile("Relay before cancelled login", "https://cancel.example", "cancel-test-key"));
        var originalAuth = Encoding.UTF8.GetBytes(CreateApiAuth("live-api-key"));
        var originalConfig = Encoding.UTF8.GetBytes("# keep current API\r\nmodel_provider = \"relay\"\r\nopenai_base_url = \"https://live.example\"\r\nunknown = [1, \"future\"]\r\n");
        fixture.Files.WriteAtomic(fixture.Paths.AuthFile, originalAuth);
        fixture.Files.WriteAtomic(fixture.Paths.ConfigFile, originalConfig);
        fixture.Runtime.LoginFailure = new OperationCanceledException("synthetic user cancellation");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.AddOfficialInteractivelyAsync());

        Assert.Equal(originalAuth, fixture.Files.ReadAllBytes(fixture.Paths.AuthFile));
        Assert.Equal(originalConfig, fixture.Files.ReadAllBytes(fixture.Paths.ConfigFile));
        Assert.Empty(fixture.Registry.Load().OfficialProfiles);
        var oauthDirectory = Path.Combine(fixture.Paths.DataDirectory, "oauth-temp");
        Assert.True(Directory.Exists(oauthDirectory));
        Assert.Empty(Directory.GetFileSystemEntries(oauthDirectory));
        Assert.False(fixture.Files.FileExists(fixture.Paths.TransactionFile));
    }

    private static string CreateApiAuth(string key) => JsonSerializer.Serialize(new Dictionary<string, string> { ["OPENAI_API_KEY"] = key });

    internal static string CreateOfficialAuth(string suffix)
    {
        var claims = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["email"] = $"switch-{suffix}@example.invalid",
            ["https://api.openai.com/auth"] = new Dictionary<string, object?>
            {
                ["chatgpt_account_id"] = $"switch-account-{suffix}",
                ["chatgpt_user_id"] = $"switch-user-{suffix}",
                ["chatgpt_plan_type"] = "plus"
            }
        });
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return JsonSerializer.Serialize(new { auth_mode = "chatgpt", tokens = new { id_token = $"test.{payload}.signature", account_id = $"switch-account-{suffix}", access_token = "synthetic-access", refresh_token = "synthetic-refresh" } });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TestProtector _protector = new();
        public Fixture(SwitcherPaths? overridePaths = null, bool actualHistory = false)
        {
            Root = Path.Combine(Path.GetTempPath(), "codex-switch-service-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Paths = overridePaths ?? SwitcherPaths.FromEnvironment(Path.Combine(Root, "codex home"), Path.Combine(Root, "switcher data"));
            Files = new PhysicalSwitcherFileSystem();
            Registry = new ProfileRegistryStore(Files, Paths, _protector);
            var vault = new CredentialVault(Files, _protector, Registry, Paths);
            Executor = new AtomicSwitchExecutor(Files, new SwitchTransactionStore(Files, _protector, Paths));
            Profiles = new ProfileRepository(Registry, vault, Paths, Files, Executor);
            Management = new ProfileManagementService(Profiles, new CodexAuthClassifier());
            Config = new TomlConfigEditor();
            Catalogs = new TestCatalogProvider(Paths);
            Runtime = new TestCodexRuntime(Files, Paths);
            Service = CreateService(Catalogs, actualHistory);
        }

        public SwitcherService CreateService(IModelCatalogProvider catalogs, bool actualHistory) => new(Paths, Files, new TestLock(), Executor,
            Profiles, new CodexAuthClassifier(), Management, Config, Runtime, new EmptyDesktopStatePlanner(), catalogs, new TestProjects(),
            actualHistory ? new HistoryCompatibilityService(Files, Paths) : new TestHistory());

        public string Root { get; }
        public SwitcherPaths Paths { get; }
        public PhysicalSwitcherFileSystem Files { get; }
        public ProfileRegistryStore Registry { get; }
        public ProfileRepository Profiles { get; }
        public AtomicSwitchExecutor Executor { get; }
        public ProfileManagementService Management { get; }
        public TomlConfigEditor Config { get; }
        public TestCatalogProvider Catalogs { get; }
        public TestCodexRuntime Runtime { get; }
        public SwitcherService Service { get; }
        public void Dispose() { try { Directory.Delete(Root, recursive: true); } catch (IOException) { } }
    }

    private sealed class TestProtector : ISecretProtector
    {
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }

    private sealed class TestLock : IOperationLock
    {
        public ValueTask<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken) => ValueTask.FromResult<IAsyncDisposable>(new Releaser());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        private sealed class Releaser : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }

    internal sealed class TestCodexRuntime(ISwitcherFileSystem files, SwitcherPaths paths) : ICodexRuntime
    {
        public Func<ProfileKind, CancellationToken, string?, Task>? Verification { get; set; }
        public bool FailVerification { get; set; }
        public Exception LoginFailure { get; set; } = new InvalidOperationException("interactive login must not run in tests");
        public Task<IReadOnlyList<string>> FindRunningProcessNamesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task VerifyAuthenticationAsync(ProfileKind expectedKind, CancellationToken cancellationToken, string? codexHome = null)
        {
            if (Verification is not null) return Verification(expectedKind, cancellationToken, codexHome);
            if (FailVerification) throw new InvalidOperationException("synthetic verification failure");
            var currentHome = codexHome ?? paths.CodexHome;
            var auth = files.ReadAllText(Path.Combine(currentHome, "auth.json"));
            if (new CodexAuthClassifier().Classify(auth) != expectedKind) throw new InvalidDataException("synthetic identity mismatch");
            return Task.CompletedTask;
        }
        public string? LoginAuth { get; set; }
        public Task LoginInteractivelyAsync(string codexHome, CancellationToken cancellationToken) => LoginAuth is null
            ? Task.FromException(LoginFailure)
            : File.WriteAllTextAsync(Path.Combine(codexHome, "auth.json"), LoginAuth, cancellationToken);
        public void EnsureNoAuthenticationOverrides() { }
        public IReadOnlyList<string> GetAuthenticationOverrides() => [];
        public IReadOnlyDictionary<string, string?> GetProcessEnvironment() => new Dictionary<string, string?>();
    }

    private sealed class VerifyingRunner(Action<ProcessRequest> verify, Func<ProcessRequest, ProcessResult>? response = null) : IProcessRunner
    {
        public int Calls { get; private set; }
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            verify(request);
            return Task.FromResult(response?.Invoke(request) ?? new ProcessResult(0, "Logged in using an API key", "", false));
        }
    }

    private sealed class EmptyDesktopStatePlanner : IDesktopStatePlanner
    {
        public DesktopStatePlan CreatePlan(ProfileKind targetKind, string? sourceAuth, string? targetAuth, string? officialAuth) => new([], 0, false, false);
    }

    internal sealed class TestCatalogProvider(SwitcherPaths paths) : IModelCatalogProvider
    {
        public int SyncCount { get; private set; }
        public string ResolveApiCatalog(ApiProfile profile) => string.IsNullOrWhiteSpace(profile.ModelCatalogJson) ? paths.DefaultManualModelCatalogFile : Path.GetFullPath(profile.ModelCatalogJson);
        public string EnsureManualCatalogFile(ApiProfile profile) => ResolveApiCatalog(profile);
        public Task<CatalogSyncSummary> SyncOfficialSnapshotAsync(string authJson, OfficialProfile profile, string currentConfig,
            string? organization, string? project, CancellationToken cancellationToken)
        {
            SyncCount++;
            return Task.FromResult(new CatalogSyncSummary(true, "synthetic snapshot", Path.Combine(paths.ModelCatalogDirectory, profile.Id + ".json"), 1));
        }
        public CatalogDisplay GetStatus(ProfileEntry profile, ProfileKind kind, string? sourceName = null) => new("test", "", false, "", "", "");
    }

    private sealed class TestProjects : IProjectProjectionService
    {
        public Task<ProjectProjectionSummary> PrepareAsync(string? desktopOwner, bool repair, bool inferFromWorkingDirectory, IProgress<SwitchProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new ProjectProjectionSummary(false, "synthetic project check", 0, 0, 0, ""));
    }

    private sealed class TestHistory : IHistoryCompatibilityService
    {
        public Task<HistoryPreparationResult> PrepareAsync(bool fullScan, IProgress<SwitchProgress>? progress, CancellationToken cancellationToken, Func<int, bool>? confirmCompactions = null) =>
            Task.FromResult(new HistoryPreparationResult(true, false, "synthetic history prepared", 0, 0, ""));
    }
}
