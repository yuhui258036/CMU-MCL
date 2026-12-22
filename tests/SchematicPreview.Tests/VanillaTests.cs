// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using CMUmcl.Content;

internal static partial class Program
{
    private static int VanillaUi(string[] args)
    {
        _output = Path.GetFullPath(args[1]);
        SchematicPreviewSession.RootOverride = Path.Combine(_output, "component");
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        int code = 1;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                Check(SchematicVanillaMaterials.ReadCache() != null, "run --vanilla-live before this UI check");
                SchematicPreviewSession.InstallLocal(Path.Combine(args[2], "component.json"));
                await Ui(args[3], "");
                Console.WriteLine($"PASS {_checks} vanilla UI checks");
                code = 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); }
            finally { app.Shutdown(); }
        }));
        app.Run();
        return code;
    }

    private static async Task<int> VanillaMain(string[] args)
    {
        bool live = args[0] == "--vanilla-live";
        string root = live ? Path.GetFullPath(args[1]) : Path.Combine(Path.GetTempPath(), "cmumcl-vanilla-" + Guid.NewGuid().ToString("N"));
        SchematicPreviewSession.RootOverride = Path.Combine(root, "component");
        LauncherPaths.RootOverride = root;
        try
        {
            if (live)
            {
                var result = await SchematicVanillaMaterials.Shared.SyncAsync(true);
                if (result.Pack == null || result.Warning != null) throw new Exception(result.Warning ?? "No pack");
                var path = SchematicVanillaMaterials.PackPath(result.Pack);
                using var zip = ZipFile.OpenRead(path);
                Console.WriteLine($"Java {result.Pack.Version} / {zip.Entries.Count} resources / {path}");
                Check(zip.GetEntry("assets/minecraft/blockstates/brittle_ice.json") != null &&
                    zip.GetEntry("assets/minecraft/models/block/brittle_ice_0.json") != null &&
                    zip.GetEntry("assets/minecraft/textures/block/brittle_ice_0.png") != null, "26.4 ice block resources");
                Check(zip.Entries.All(e => e.FullName == "pack.mcmeta" || e.FullName.StartsWith("assets/minecraft/")), "no program files");
                return 0;
            }

            var server = new VanillaServer();
            using var http = new HttpClient(server);
            var sync = new SchematicVanillaMaterials(http, new[] { LauncherPaths.MinecraftDirectory });
            var first = await sync.SyncAsync();
            if (first.Pack == null) throw new Exception($"Bootstrap failed after {server.Requests} requests and {server.Downloads} downloads: {first.Warning}");
            Check(first.Pack?.Version == "26.4.1" && server.Downloads == 1, "latest.release beats a newer snapshot");
            string zipPath = SchematicVanillaMaterials.PackPath(first.Pack!);
            using (var files = ZipFile.OpenRead(zipPath))
            {
                Check(files.GetEntry("assets/minecraft/textures/block/stone.png") != null &&
                    files.GetEntry("assets/minecraft/textures/block/test.png.mcmeta") != null &&
                    files.GetEntry("assets/minecraft/models/block/stone.json") != null &&
                    files.GetEntry("Example.class") == null && files.GetEntry("version.json") == null, "asset-only snapshot");
            }
            int requests = server.Requests;
            Check((await sync.SyncAsync()).Pack == first.Pack && requests == server.Requests, "fresh cache needs no HTTP");
            await sync.SyncAsync(true);
            Check(server.Requests == requests + 1 && server.Downloads == 1, "unchanged release needs only manifest");

            server.Prepare("26.5");
            foreach (string mode in new[] { "offline", "snapshot", "redirect", "host", "metadata", "client", "truncated" })
            {
                server.Failure = mode;
                var fallback = await sync.SyncAsync(true);
                Check(fallback.Warning != null && fallback.Pack?.Sha256 == first.Pack!.Sha256 &&
                    SchematicVanillaMaterials.ReadCache()?.Version == "26.4.1", mode + " preserves prior pack");
            }
            server.Failure = "";
            int downloads = server.Downloads;
            string local = Path.Combine(LauncherPaths.MinecraftDirectory, "versions", "26.5");
            Directory.CreateDirectory(local);
            File.WriteAllBytes(Path.Combine(local, "26.5.jar"), server.Jar);
            // Simulate starting the launcher again after the check interval.
            string state = Path.Combine(SchematicPreviewSession.ComponentRoot, "vanilla", "active.json");
            File.WriteAllText(state, JsonSerializer.Serialize(first.Pack! with { CheckedUtc = DateTime.UtcNow.AddHours(-7) }));
            var restarted = new SchematicVanillaMaterials(http, new[] { LauncherPaths.MinecraftDirectory });
            var next = await restarted.SyncAsync();
            Check(next.Pack?.Version == "26.5" && server.Downloads == downloads, "automatic check selects next stable release using the local JAR");
            Check(!File.Exists(zipPath), "stale cache pruned after switch");
            server.Prepare("26.4.1");
            Check((await restarted.SyncAsync(true)).Pack?.Version == "26.5", "stale metadata cannot downgrade");
            server.Prepare("26.5");
            File.WriteAllText(SchematicVanillaMaterials.PackPath(next.Pack!), "broken cache");
            Check(SchematicVanillaMaterials.ReadCache() == null, "damaged local files are not selected");
            File.WriteAllText(Path.Combine(local, "26.5.jar"), "wrong client");
            var restored = await restarted.SyncAsync(true);
            Check(restored.Pack?.Version == "26.5" && server.Downloads == downloads + 1, "corrupt local copy replaced by verified client");
            Check(!Directory.EnumerateFiles(SchematicPreviewSession.ComponentRoot, "*.tmp", SearchOption.AllDirectories).Any(), "no client download left in the cache");
            Console.WriteLine($"PASS {_checks} vanilla sync checks");
            return 0;
        }
        catch (Exception error) { Console.WriteLine(error); return 1; }
        finally
        {
            LauncherPaths.RootOverride = null;
            SchematicPreviewSession.RootOverride = null;
            if (!live && Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class VanillaServer : HttpMessageHandler
    {
        internal string Failure = "";
        internal int Requests, Downloads;
        internal byte[] Jar = Array.Empty<byte>();
        private string _id = "";
        internal VanillaServer() => Prepare("26.4.1");
        internal void Prepare(string id)
        {
            _id = id;
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                void Add(string name, object value)
                {
                    using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    JsonSerializer.Serialize(stream, value);
                }
                Add("version.json", new { id, stable = true, pack_version = new { resource_major = 104, resource_minor = 0 } });
                Add("Example.class", 0);
                Add("assets/minecraft/textures/block/test.png.mcmeta", new { animation = new { } });
                for (int i = 0; i < 2500; i++)
                {
                    string name = i == 0 ? "stone" : "block_" + i;
                    Add("assets/minecraft/models/block/" + name + ".json", new { });
                    if (i >= 1200) continue;
                    Add("assets/minecraft/blockstates/" + name + ".json", new { });
                    Add("assets/minecraft/textures/block/" + name + ".png", i);
                }
            }
            Jar = output.ToArray();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (Failure == "offline") throw new HttpRequestException("offline");
            string HashOf(byte[] data) => Compat.Hex(Compat.Sha1(data)).ToLowerInvariant();
            var jarHash = HashOf(Jar);
            string download = $"https://piston-data.mojang.com/v1/objects/{jarHash}/client.jar";
            var client = new { sha1 = jarHash, size = Jar.Length, url = Failure == "host" ? "https://example.invalid/client.jar" : download };
            byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(new { id = _id, type = "release", downloads = new { client } });
            string sha1 = HashOf(metadata);
            string url = $"https://piston-meta.mojang.com/v1/packages/{sha1}/{_id}.json";
            byte[] body;
            if (request.RequestUri!.AbsoluteUri == SchematicVanillaMaterials.ManifestUrl)
            {
                var latest = new { release = _id, snapshot = "27.1-snapshot-1" };
                var versions = new[] { new { id = latest.snapshot, type = "snapshot", url, sha1 },
                    new { id = _id, type = Failure == "snapshot" ? "snapshot" : "release", url, sha1 } };
                body = JsonSerializer.SerializeToUtf8Bytes(new { latest, versions });
            }
            else if (request.RequestUri.AbsoluteUri == url)
                body = Failure == "metadata" ? new byte[8] : metadata;
            else if (request.RequestUri.AbsoluteUri == download)
            {
                Downloads++;
                body = Failure switch { "client" => new byte[Jar.Length], "truncated" => new byte[12], _ => Jar };
            }
            else throw new InvalidOperationException("unexpected URL");
            return Task.FromResult(new HttpResponseMessage(Failure == "redirect" ? HttpStatusCode.Redirect : HttpStatusCode.OK)
                { RequestMessage = request, Content = new ByteArrayContent(body) });
        }
    }
}
