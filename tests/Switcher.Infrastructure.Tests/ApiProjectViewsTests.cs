using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Switcher.Core.Paths;
using Switcher.Core.Profiles;
using Switcher.Core.Switching;
using Switcher.Infrastructure.Files;
using Switcher.Infrastructure.History;
using Switcher.Infrastructure.Processes;
using Switcher.Infrastructure.Profiles;
using Switcher.Infrastructure.CodexAdapters;
using Switcher.Infrastructure.Security;
using Switcher.Infrastructure.Switching;

namespace Switcher.Infrastructure.Tests;

public sealed class ApiProjectViewsTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("project views 中文 ");
    private readonly string id = Guid.NewGuid().ToString();
    private readonly string backend = Guid.CreateVersion7().ToString();
    private readonly string[] chats = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid().ToString()).ToArray();
    private readonly string owner = new CodexAuthClassifier().GetOfficialOwner(SwitcherServiceBehaviorTests.CreateOfficialAuth("view"));
    private readonly SwitcherPaths paths;
    private readonly ApiProjectViews views;
    private readonly AtomicSwitchExecutor executor;
    private readonly PhysicalSwitcherFileSystem files = new();
    private readonly CurrentUserDpapiProtector protector;
    private readonly string original;
    private const string Projects = "local-projects";
    private const string Membership = "thread-project-assignments";

    public ApiProjectViewsTests()
    {
        paths = new(root.FullName, Path.Combine(root.FullName, "data"));
        protector = new(paths.CodexHome);
        views = new(paths, files, protector);
        executor = new(files, new SwitchTransactionStore(files, protector, paths));
        var binding = new { userId = "switch-user-view", accountId = "switch-account-view", projectId = "g-p-synthetic" };
        var project = new { id, name = "example", rootPaths = new[] {root.FullName}, chatGptBacking = binding };
        Sql(paths.ProjectStateDatabase, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE projects(id TEXT PRIMARY KEY,name TEXT,metadata TEXT,position INTEGER,created_at_ms INTEGER,updated_at_ms INTEGER);
            CREATE TABLE project_roots(project_id TEXT REFERENCES projects(id),position INTEGER,path TEXT);
            CREATE TABLE threads(id TEXT PRIMARY KEY,project_id TEXT REFERENCES projects(id),archived INTEGER DEFAULT 0,source TEXT DEFAULT 'vscode',thread_source TEXT DEFAULT 'user',cwd TEXT);
            INSERT INTO projects VALUES($a,'example',$b,0,1,1);
            INSERT INTO project_roots VALUES($a,0,$c)
            """, backend, JsonSerializer.Serialize(new Dictionary<string,string> { ["codex.localProjectId"] = id, ["codex.chatGptBacking"] = JsonSerializer.Serialize(binding) }), root.FullName);
        foreach (var chat in chats.Take(10))
            Sql(paths.ProjectStateDatabase, "INSERT INTO threads(id,cwd,project_id) VALUES($a,$b,$c)",chat,root.FullName,chat==chats[0]?backend:DBNull.Value);
        Sql(paths.ProjectStateDatabase,"UPDATE threads SET archived=1 WHERE id=$a",chats[7]);
        Sql(paths.DesktopStateDatabase,"PRAGMA journal_mode=WAL; CREATE TABLE settings(scope TEXT,key TEXT,value TEXT,PRIMARY KEY(scope,key))");
        Set(Projects, new Dictionary<string,object> { [id] = project });
        Set("project-order", new[]{id});
        Set("thread-project-membership-host-ids",chats.ToDictionary(i=>i,i=>i==chats[8]?"elsewhere":"local"));
        Set("projectless-thread-ids",new[]{chats[9]});
        Set(Membership,chats.ToDictionary(i=>i,_=>new {projectKind="local",projectId=id}));
        Set("app-server-project-id-by-legacy-project-id-by-host",new Dictionary<string,object>{["local:"+root.FullName]=new Dictionary<string,string>{{id,backend}}});
        Sql(paths.DesktopStateDatabase,"INSERT INTO settings VALUES('electron-owner-atoms:signed-out','unified-sidebar-project-order-v1','[]')");
        original = Get(Projects)[id]!.ToJsonString();
    }

    private static object? Sql(string path,string sql,params object[] args)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=path,Pooling=false}.ConnectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i=0; i<args.Length; i++) cmd.Parameters.AddWithValue("$"+(char)('a'+i),args[i]);
        return cmd.ExecuteScalar();
    }
    private void Set(string key,object data) => Sql(paths.DesktopStateDatabase,"INSERT OR REPLACE INTO settings VALUES('global',$a,$b)",key,JsonSerializer.Serialize(data));
    private JsonNode Get(string key) => JsonNode.Parse((string)Sql(paths.DesktopStateDatabase,"SELECT value FROM settings WHERE key=$a",key)!)!;
    private string? Parent(string chat) => Sql(paths.ProjectStateDatabase,"SELECT project_id FROM threads WHERE id=$a",chat) as string;
    private Task Apply(IReadOnlyList<FileMutation> plan, bool fail=false) =>
        executor.ExecuteAsync(new OperationPlan(Guid.NewGuid().ToString("N"),"test",plan,DateTimeOffset.UtcNow),
            fail ? _ => throw new InvalidOperationException("rollback") : null,CancellationToken.None);
    private Task Enable() => Apply(views.Plan(ProfileKind.Api,owner,Assert.Single(views.Choices(owner))));

    [Fact]
    public async Task Api_view_is_reversible_idempotent_and_preserves_all_exclusions()
    {
        await Enable();
        var alias = Parent(chats[0]);
        Assert.NotNull(alias);
        Assert.NotEqual(backend,alias);
        Assert.Equal(2,Get(Projects).AsObject().Count);
        Assert.Equal(original,Get(Projects)[id]!.ToJsonString());
        Assert.Null(Get(Projects)[alias]!["chatGptBacking"]);
        Assert.All(chats.Take(7),i => {Assert.Equal(alias,Parent(i)); Assert.Equal(alias,Get(Membership)[i]!["projectId"]!.ToString());});
        Assert.All(chats.Skip(7),i=>Assert.Equal(id,Get(Membership)[i]!["projectId"]!.ToString()));
        Assert.Empty(views.Plan(ProfileKind.Api,owner));
        Assert.True(Assert.Single(views.Choices(owner)).Enabled);
        Assert.Equal("codex:project:"+alias, Get("unified-sidebar-project-order-v1")[0]!.ToString());
        await Apply(views.Plan(ProfileKind.Official,owner));
        Assert.Single(Get(Projects).AsObject());
        Assert.All(chats,i=>Assert.Equal(id,Get(Membership)[i]!["projectId"]!.ToString()));
        Assert.Equal(backend,Parent(chats[0]));
        Assert.All(chats.Skip(1),i=>Assert.Null(Parent(i)));
        Assert.Empty(Get("unified-sidebar-project-order-v1").AsArray());
        Assert.Empty(views.Plan(ProfileKind.Api,"different-owner"));
        await Apply(views.Plan(ProfileKind.Api,owner));
        await Apply(views.Plan(ProfileKind.Api,owner,Assert.Single(views.Choices(owner))));
        Assert.False(Assert.Single(views.Choices(owner)).Enabled);
        Assert.Empty(views.Plan(ProfileKind.Api,owner));
    }

    [Fact]
    public async Task Verification_failure_restores_both_databases_and_control_file()
    {
        var before = File.ReadAllBytes(paths.DesktopStateDatabase);
        var stateBefore = File.ReadAllBytes(paths.ProjectStateDatabase);
        var plan = views.Plan(ProfileKind.Api,owner,Assert.Single(views.Choices(owner)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(plan,true));
        Assert.Equal(before,File.ReadAllBytes(paths.DesktopStateDatabase));
        Assert.Equal(stateBefore,File.ReadAllBytes(paths.ProjectStateDatabase));
        Assert.False(Assert.Single(views.Choices(owner)).Enabled);
        Assert.False(File.Exists(paths.TransactionFile));
        var backup = Directory.EnumerateFiles(paths.ProjectBackupsDirectory,"state_5.sqlite.dpapi",SearchOption.AllDirectories).Single();
        Assert.Equal(stateBefore,protector.Unprotect(File.ReadAllBytes(backup)));
    }

    [Fact]
    public async Task New_chats_remain_local_and_moved_or_deleted_chats_are_not_recovered()
    {
        await Enable();
        var alias = Parent(chats[0])!;
        var fresh = Guid.NewGuid().ToString();
        Sql(paths.ProjectStateDatabase,"INSERT INTO threads(id,project_id) VALUES($a,$b)",fresh,alias);
        var map = Get(Membership);
        map[fresh] = map[chats[0]]!.DeepClone();
        map.AsObject().Remove(chats[1]);
        map.AsObject().Remove(chats[2]);
        Sql(paths.ProjectStateDatabase,"DELETE FROM threads WHERE id=$a",chats[1]);
        Sql(paths.ProjectStateDatabase,"UPDATE threads SET project_id=null WHERE id=$a",chats[2]);
        Set(Membership,map);
        await Apply(views.Plan(ProfileKind.Official,owner));
        Assert.Null(Get(Membership)[chats[1]]);
        Assert.Null(Get(Membership)[chats[2]]);
        Assert.Equal(alias,Parent(fresh));
        Assert.Equal(alias,Get(Membership)[fresh]!["projectId"]!.ToString());
        Assert.Equal(id,Get(Membership)[chats[0]]!["projectId"]!.ToString());
        Assert.Equal(original,Get(Projects)[id]!.ToJsonString());
        Assert.Equal("example (API 本地)",Get(Projects)[alias]!["name"]!.ToString());
        await Apply(views.Plan(ProfileKind.Api,owner));
        Assert.Equal(alias,Parent(chats[0]));
        Assert.Equal(alias,Parent(fresh));
        Assert.Equal(2,Get(Projects).AsObject().Count);
        await Apply(views.Plan(ProfileKind.Official,owner));
        Assert.Equal(backend,Parent(chats[0]));
        Assert.Equal(alias,Parent(fresh));
        Assert.Null(Get(Membership)[chats[1]]);
    }

    [Fact]
    public async Task Removing_the_temporary_project_does_not_restore_it_on_disable()
    {
        await Enable();
        var alias = Parent(chats[0])!;
        var projects = Get(Projects);
        projects.AsObject().Remove(alias);
        Set(Projects,projects);
        Assert.Throws<InvalidOperationException>(() => views.Plan(ProfileKind.Official,owner));
        await Apply(views.Plan(ProfileKind.Api,owner,Assert.Single(views.Choices(owner))));
        Assert.False(Assert.Single(views.Choices(owner)).Enabled);
        Assert.Null(Get(Projects)[alias]);
    }

    [Fact]
    public async Task Official_opt_in_is_deferred_and_does_not_replay_changed_files()
    {
        var choice = Assert.Single(views.Choices(owner));
        var activation = views.Plan(ProfileKind.Official, owner, choice);
        Assert.Single(activation);
        await Apply(activation);
        Assert.Single(Get(Projects).AsObject());
        var changes = views.Plan(ProfileKind.Api,owner);
        Set("other-preference","new preference");
        await Assert.ThrowsAsync<IOException>(() => Apply(changes));
        Assert.Equal("new preference",Get("other-preference").ToString());
        Assert.Equal(backend,Parent(chats[0]));
        Assert.Single(Get(Projects).AsObject());
    }

    [Fact]
    public void Rejects_other_owners_pending_deletions_and_open_writers()
    {
        var choice = Assert.Single(views.Choices(owner));
        Assert.Throws<InvalidOperationException>(()=>views.Plan(ProfileKind.Api,"other",choice));
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=paths.DesktopStateDatabase,Pooling=false }.ConnectionString))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO settings VALUES('global','dummy','[]')";
            cmd.ExecuteNonQuery();
            Assert.ThrowsAny<IOException>(()=>views.Plan(ProfileKind.Api,owner,choice));
        }
        Set("electron-owner-value:app-server-pending-project-deletions-by-host:test",new Dictionary<string,object>{["local:"+root.FullName]=new Dictionary<string,object>{{id,new {projectId=backend}}}});
        Assert.Throws<InvalidDataException>(()=>views.Plan(ProfileKind.Api,owner,choice));
    }

    [Fact]
    public async Task Sqlite_desktop_does_not_replay_a_stale_json_membership()
    {
        File.WriteAllText(paths.DesktopGlobalStateFile,JsonSerializer.Serialize(new Dictionary<string,object>{["projectless-thread-ids"]=new[]{chats[0]}}));
        var service = new ProjectProjectionService(files,paths,protector);
        var result = await service.PrepareAsync(owner,true,false,null,CancellationToken.None);
        Assert.False(result.Changed);
        Assert.Equal(backend,Parent(chats[0]));
    }

    [Fact]
    public async Task Different_accounts_and_identically_named_projects_are_independent()
    {
        var second = "local-" + Guid.NewGuid().ToString("N");
        var otherRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "另一个 项目")).FullName;
        var otherBinding = new { userId = "switch-user-view", accountId = "work", projectId = "g-p-other" };
        var otherOwner = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] {"switch-user-view","work"})));
        var projects = Get(Projects);
        projects[second] = JsonSerializer.SerializeToNode(new { id = second, name = "example", rootPaths = new[] {otherRoot}, chatGptBacking = otherBinding });
        Set(Projects, projects);
        Set("project-order", new[] { id, second });
        Sql(paths.ProjectStateDatabase, "INSERT INTO projects VALUES($a,'example',$b,1,1,1); INSERT INTO project_roots VALUES($a,0,$c)",
            second, JsonSerializer.Serialize(new Dictionary<string,string> { ["codex.localProjectId"] = second, ["codex.chatGptBacking"] = JsonSerializer.Serialize(otherBinding) }), otherRoot);
        Assert.Empty(views.Choices(null));
        var first = Assert.Single(views.Choices(owner));
        var other = Assert.Single(views.Choices(otherOwner));
        Assert.Equal(second, other.Id);
        Assert.Contains(otherRoot, other.Label);
        Assert.NotEqual(first.Label, other.Label);
        await Apply(views.Plan(ProfileKind.Official, owner, first));
        await Apply(views.Plan(ProfileKind.Official, otherOwner, other));
        await Apply(views.Plan(ProfileKind.Api, otherOwner));
        Assert.Equal(backend, Parent(chats[0]));
        Assert.Equal(3, Get(Projects).AsObject().Count);
        await Apply(views.Plan(ProfileKind.Official, null));
        await Apply(views.Plan(ProfileKind.Api, owner));
        Assert.NotEqual(backend, Parent(chats[0]));
        Assert.Equal(3, Get(Projects).AsObject().Count);
        await Apply(views.Plan(ProfileKind.Official, null));
        Assert.Equal(2, Get(Projects).AsObject().Count);
        Assert.Equal(backend, Parent(chats[0]));
    }

    [Fact]
    public async Task Disabled_project_with_new_chats_can_be_enabled_again_without_duplicate_roots()
    {
        await Enable();
        var alias = Parent(chats[0])!;
        var fresh = Guid.NewGuid().ToString();
        Sql(paths.ProjectStateDatabase, "INSERT INTO threads(id,project_id) VALUES($a,$b)", fresh, alias);
        await Apply(views.Plan(ProfileKind.Api, owner, Assert.Single(views.Choices(owner))));
        Assert.Equal(backend, Parent(chats[0]));
        Assert.Empty(views.Plan(ProfileKind.Api, owner));
        await Enable();
        Assert.Equal(alias, Parent(chats[0]));
        Assert.Equal(alias, Parent(fresh));
        Assert.Equal(2, Get(Projects).AsObject().Count);
    }

    [Fact]
    public async Task Empty_project_without_optional_settings_does_not_invent_chat_membership()
    {
        Sql(paths.DesktopStateDatabase, "DELETE FROM settings WHERE key IN ('thread-project-assignments','thread-project-membership-host-ids','projectless-thread-ids','unified-sidebar-project-order-v1')");
        await Enable();
        Assert.Equal(2, Get(Projects).AsObject().Count);
        Assert.Equal(backend, Parent(chats[0]));
        await Apply(views.Plan(ProfileKind.Official, null));
        Assert.Single(Get(Projects).AsObject());
        Assert.Null(Sql(paths.DesktopStateDatabase, "SELECT value FROM settings WHERE key=$a", Membership));
    }

    [Fact]
    public void Stale_selection_and_conflicting_backing_are_rejected_without_writes()
    {
        var choice = Assert.Single(views.Choices(owner));
        Assert.Throws<InvalidOperationException>(() => views.Plan(ProfileKind.Api, owner, choice with { Root = Path.GetTempPath() }));
        var projects = Get(Projects);
        projects[id]!["chatGptBackingCreation"] = JsonSerializer.SerializeToNode(new { userId = "other", accountId = "account" });
        Set(Projects, projects);
        Assert.Empty(views.Choices(owner));
        Assert.Throws<InvalidDataException>(() => views.Plan(ProfileKind.Api, owner, choice));
        Assert.False(File.Exists(paths.ProjectViewsFile));
        Assert.Equal(backend, Parent(chats[0]));
    }

    [Fact]
    public async Task Encrypted_view_backups_follow_retention_and_preserve_unrecognized_files()
    {
        var storage = new Switcher.Infrastructure.Storage.StorageMaintenanceService(paths, new WindowsOperationLock());
        await Enable();
        var folder = Directory.GetDirectories(paths.ProjectViewBackupsDirectory).Single();
        var extra = Path.Combine(folder, "personal.txt");
        File.WriteAllText(extra, "keep");
        for (int i = 0; i < 5; i++)
            await Apply(views.Plan(i % 2 == 0 ? ProfileKind.Official : ProfileKind.Api, owner));
        Assert.Equal(2, (await storage.MaintainAsync()).BackupsRemoved);
        Assert.Equal(4, Directory.GetDirectories(paths.ProjectViewBackupsDirectory).Length);
        Assert.Equal("keep", File.ReadAllText(extra));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Switch_service_applies_selected_view_and_preserves_original_on_failure(bool quick, bool fail)
    {
        Sql(paths.ProjectStateDatabase, """
            ALTER TABLE threads ADD COLUMN model_provider TEXT DEFAULT 'openai';
            ALTER TABLE threads ADD COLUMN name TEXT;
            ALTER TABLE threads ADD COLUMN title TEXT DEFAULT 'local test';
            ALTER TABLE threads ADD COLUMN updated_at INTEGER DEFAULT 1;
            """);
        var host = ApplicationHost.Create(paths);
        var runtime = new SwitcherServiceBehaviorTests.TestCodexRuntime(files, paths);
        var repository = new ProfileRepository(host.Registry, new CredentialVault(files, protector, host.Registry, paths), paths, files, executor);
        var service = new SwitcherService(paths, files, host.OperationLock, executor, repository, new CodexAuthClassifier(),
            host.Profiles, host.ConfigEditor, runtime, new DesktopStateAdapter(files, protector, paths),
            new SwitcherServiceBehaviorTests.TestCatalogProvider(paths), host.Projects, host.History, views);
        var auth = SwitcherServiceBehaviorTests.CreateOfficialAuth("view");
        var official = host.Profiles.ImportOfficial("Mock official", auth);
        var api = host.Profiles.AddApi(new("Mock API", "https://relay.example.invalid/v1", "synthetic-key"));
        File.WriteAllText(paths.AuthFile, auth);
        File.WriteAllText(paths.ConfigFile, "model_provider = 'openai'\n# user setting\n");
        Assert.Equal(7, host.Service.LinkedChats().Count);
        var choice = Assert.Single(host.Service.ProjectViewChoices());
        Assert.False(choice.Enabled);
        await service.ChangeProjectViewAsync(choice, CancellationToken.None);
        Assert.Equal(backend, Parent(chats[0]));
        var control = File.ReadAllBytes(paths.ProjectViewsFile);
        runtime.FailVerification = fail;
        if (fail)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SwitchAsync(ProfileKind.Api, api.Id, quick));
            Assert.Equal(auth, File.ReadAllText(paths.AuthFile));
            Assert.Equal(control, File.ReadAllBytes(paths.ProjectViewsFile));
            Assert.Single(Get(Projects).AsObject());
        }
        else
        {
            await service.SwitchAsync(ProfileKind.Api, api.Id, quick);
            Assert.NotEqual(backend, Parent(chats[0]));
            Assert.True(Assert.Single(host.Service.ProjectViewChoices()).Enabled);
            Assert.Empty(host.Service.LinkedChats());
            await service.SwitchAsync(ProfileKind.Official, official.Id, quick);
            Assert.Equal(7, host.Service.LinkedChats().Count);
        }
        Assert.Contains("# user setting", File.ReadAllText(paths.ConfigFile));
        Assert.Equal(original, Get(Projects)[id]!.ToJsonString());
        Assert.Equal(backend, Parent(chats[0]));
        Assert.False(File.Exists(paths.TransactionFile));
    }

    public void Dispose() { root.Delete(true); }
}
