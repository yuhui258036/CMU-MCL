// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMUmcl.Network;

namespace CMUmcl.Content;

internal sealed record VanillaPack(string Version, string Sha256, DateTime CheckedUtc);
internal sealed record VanillaSync(VanillaPack? Pack, string? Warning = null);

// Only the launcher goes online. A worker receives a read-only snapshot of the
// selected block assets, never a client JAR, network credentials or a game path.
internal sealed class SchematicVanillaMaterials
{
    private const string Meta = "https://piston-meta.mojang.com";
    internal const string ManifestUrl = Meta + "/mc/game/version_manifest_v2.json";
    private const string Data = "https://piston-data.mojang.com/v1/objects/";
    private const int MiB = 1024 * 1024;
    internal const int PackLimit = 64 * MiB;
    private sealed record Client(string Id, string Sha1, int Size);
    // Offline bootstrap from an installed client, even without a cached manifest.
    private static readonly Client[] OfflineClients =
    {
        new("26.4.1", "c51ee711a01fe08367403248f57ab6be85b372ac", 42629497),
        new("26.4", "4c2bf9e253762186ec9d85a4583ace96caa2a82e", 42626456)
    };
    internal static readonly SchematicVanillaMaterials Shared = new(
        new HttpClient(LauncherProxy.CreateHandler(allowAutoRedirect: false, useCookies: false))
        { Timeout = Timeout.InfiniteTimeSpan });

    private readonly HttpClient _http;
    private readonly string[]? _gameRoots;
    private readonly object _gate = new();
    private Task<VanillaSync>? _pending;
    private DateTime _retryAfter;
    private static string Root => Path.Combine(SchematicPreviewSession.ComponentRoot, "vanilla");
    private static string State => Path.Combine(Root, "active.json");
    // Keep paths short on net48. Verify the full SHA-256, including on the copied snapshot.
    internal static string PackPath(VanillaPack pack) => Path.Combine(Root, pack.Sha256.Substring(0, 24) + ".zip");

    internal SchematicVanillaMaterials(HttpClient http, string[]? gameRoots = null)
    {
        _http = http;
        _gameRoots = gameRoots;
    }

    // Navigation between the list, materials page and preview shares one download.
    internal Task<VanillaSync> SyncAsync(bool force = false)
    {
        lock (_gate)
        {
            if (_pending is { IsCompleted: false }) return _pending;
            return _pending = Task.Run(async () =>
            {
                var cached = ReadCache();
                var now = DateTime.UtcNow;
                if (!force && cached != null && cached.CheckedUtc <= now &&
                    now - cached.CheckedUtc < TimeSpan.FromHours(6)) return new VanillaSync(cached);
                if (!force && now < _retryAfter) return new VanillaSync(cached, "稍后自动重试");
                try
                {
                    SchematicPreviewSession.CheckRegularPath(Root);
                    Directory.CreateDirectory(Root);
                    string gate = Path.Combine(Root, "sync.lock");
                    SchematicPreviewSession.CheckRegularPath(gate);
                    using var held = new FileStream(gate, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                    cached = ReadCache();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    var ct = timeout.Token;
                    if (cached == null)
                    {
                        foreach (var baseline in OfflineClients)
                        {
                            using var local = LocalClient(baseline);
                            if (local == null) continue;
                            cached = Activate(baseline, local, DateTime.MinValue, ct);
                            break;
                        }
                    }
                    var pack = await UpdateAsync(cached, ct).ConfigureAwait(false);
                    _retryAfter = DateTime.MinValue;
                    return new VanillaSync(pack);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _retryAfter = DateTime.UtcNow.AddMinutes(5);
                    string warning = ex is InvalidDataException ? ex.Message :
                        ex is OperationCanceledException ? "同步超时" : "暂时无法同步正式版材质";
                    return new VanillaSync(cached, warning);
                }
            });
        }
    }

    internal static VanillaPack? ReadCache()
    {
        try
        {
            SchematicPreviewSession.CheckRegularPath(State);
            if (!File.Exists(State) || new FileInfo(State).Length > 4096) return null;
            var pack = JsonSerializer.Deserialize<VanillaPack>(File.ReadAllBytes(State));
            if (pack == null || !ValidVersion(pack.Version) || !SchematicPreviewProtocol.IsHash(pack.Sha256)) return null;
            string path = PackPath(pack);
            SchematicPreviewSession.CheckRegularPath(path);
            if (!File.Exists(path) || new FileInfo(path).Length is <= 0 or > PackLimit ||
                SchematicPreviewSession.Hash(path) != pack.Sha256) return null;
            return pack;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    private static bool ValidVersion(string? id) =>
        id is { Length: > 0 and <= 32 } && Version.TryParse(id, out var v) &&
        v.ToString() == id && v >= new Version(26, 4);

    private static string Sha1(JsonElement item)
    {
        var sha = item.GetProperty("sha1").GetString();
        if (sha?.Length != 40 || !sha.All(Compat.IsAsciiHexDigit)) throw new InvalidDataException("官方文件摘要无效");
        return sha;
    }

    private async Task<VanillaPack> UpdateAsync(VanillaPack? cached, CancellationToken ct)
    {
        using var manifest = JsonDocument.Parse(await Metadata(ManifestUrl, null, ct).ConfigureAwait(false));
        var root = manifest.RootElement;
        string id = root.GetProperty("latest").GetProperty("release").GetString() ?? "";
        if (!ValidVersion(id) || (cached != null && Version.Parse(id) < Version.Parse(cached.Version)))
            throw new InvalidDataException("正式版版本异常，已拒绝降级");
        var entry = root.GetProperty("versions").EnumerateArray().Single(e =>
            e.GetProperty("id").GetString() == id && e.GetProperty("type").GetString() == "release");
        string sha = Sha1(entry);
        string url = $"{Meta}/v1/packages/{sha}/{id}.json";
        if (entry.GetProperty("url").GetString() != url) throw new InvalidDataException("官方版本地址无效");
        if (cached?.Version == id) return Save(cached with { CheckedUtc = DateTime.UtcNow });

        using var details = JsonDocument.Parse(await Metadata(url, sha, ct).ConfigureAwait(false));
        var release = details.RootElement;
        if (release.GetProperty("id").GetString() != id || release.GetProperty("type").GetString() != "release")
            throw new InvalidDataException("不是目标正式版");
        var file = release.GetProperty("downloads").GetProperty("client");
        var client = new Client(id, Sha1(file), file.GetProperty("size").GetInt32());
        string download = Data + client.Sha1 + "/client.jar";
        if (file.GetProperty("url").GetString() != download || client.Size is <= 0 or > 128 * MiB)
            throw new InvalidDataException("官方客户端地址或大小无效");

        using var installed = LocalClient(client);
        if (installed != null) return Activate(client, installed, DateTime.UtcNow, ct);
        string temp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        using var input = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await Download(download, input, client.Size, ct).ConfigureAwait(false);
        if (!Matches(input, client)) throw new InvalidDataException("官方客户端校验失败");
        return Activate(client, input, DateTime.UtcNow, ct);
    }

    private FileStream? LocalClient(Client client)
    {
        foreach (string root in _gameRoots ?? new[] { LauncherPaths.MinecraftDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft") })
        {
            string path = Path.Combine(root, "versions", client.Id, client.Id + ".jar");
            FileStream? stream = null;
            try
            {
                if (!File.Exists(path)) continue;
                SchematicPreviewSession.CheckRegularPath(path);
                stream = File.OpenRead(path);
                if (Matches(stream, client)) return stream;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            stream?.Dispose();
        }
        return null;
    }

    private static bool Matches(Stream stream, Client client)
    {
        if (stream.Length != client.Size) return false;
        stream.Position = 0;
        bool valid = Compat.Hex(Compat.Sha1(stream)).Equals(client.Sha1, StringComparison.OrdinalIgnoreCase);
        stream.Position = 0;
        return valid;
    }

    private async Task<byte[]> Metadata(string url, string? sha, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Download(url, buffer, 4 * MiB, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        if (sha != null && !Compat.Hex(Compat.Sha1(bytes)).Equals(sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("版本信息校验失败");
        return bytes;
    }

    private async Task Download(string url, Stream output, int limit, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (limit == 4 * MiB) timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != url ||
            response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("官方资源响应异常");
        using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var abort = token.Register(input.Dispose);
        byte[] buffer = new byte[65536];
        int n;
        while ((n = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException("官方资源超过大小限制");
            await output.WriteAsync(buffer, 0, n, token).ConfigureAwait(false);
        }
    }

    private static VanillaPack Activate(Client client, Stream jar, DateTime checkedUtc, CancellationToken ct)
    {
        string temp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                BuildPack(jar, target, client.Id, ct);
            if (new FileInfo(temp).Length > PackLimit) throw new InvalidDataException("基础材质包过大");
            var pack = new VanillaPack(client.Id, SchematicPreviewSession.Hash(temp), checkedUtc);
            ct.ThrowIfCancellationRequested();
            string destination = PackPath(pack);
            SchematicPreviewSession.CheckRegularPath(destination);
            var previous = ReadCache();
            Compat.Move(temp, destination, true);
            Save(pack);
            if (previous != null && PackPath(previous) != destination)
            {
                string old = PackPath(previous);
                try { SchematicPreviewSession.CheckRegularPath(old); File.Delete(old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return pack;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static VanillaPack Save(VanillaPack pack)
    {
        string temp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            SchematicPreviewSession.CheckRegularPath(State);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, pack);
            Compat.Move(temp, State, true);
            return pack;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void BuildPack(Stream input, Stream output, string version, CancellationToken ct)
    {
        using var jar = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var info = jar.GetEntry("version.json");
        if (info == null || info.Length > 65536 || jar.Entries.Count > 150000)
            throw new InvalidDataException("无法识别客户端资源");
        using var stream = info.Open();
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (root.GetProperty("id").GetString() != version || !root.GetProperty("stable").GetBoolean())
            throw new InvalidDataException("客户端不是目标正式版");
        var format = root.GetProperty("pack_version");
        int major = format.GetProperty("resource_major").GetInt32();
        int minor = format.GetProperty("resource_minor").GetInt32();
        if (major < 104 || minor < 0) throw new InvalidDataException("客户端资源格式过旧");

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var range = new[] { major, minor };
        using (var metadata = zip.CreateEntry("pack.mcmeta").Open())
            JsonSerializer.Serialize(metadata, new { pack = new { description = "Minecraft Java " + version, min_format = range, max_format = range } });
        const string assets = "assets/minecraft/";
        var names = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        int states = 0, models = 0, blocks = 0;
        var buffer = new byte[65536];
        foreach (var file in jar.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = file.FullName;
            if (!name.StartsWith(assets, StringComparison.Ordinal)) continue;
            string path = name.Substring(assets.Length);
            if (path.StartsWith("blockstates/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)) states++;
            else if (path.StartsWith("models/block/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)) models++;
            else if (path.StartsWith("textures/", StringComparison.Ordinal) &&
                (path.EndsWith(".png", StringComparison.Ordinal) || path.EndsWith(".png.mcmeta", StringComparison.Ordinal)))
            {
                if (path.StartsWith("textures/block/", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal)) blocks++;
            }
            else continue;
            if (name.Length > 256 || name.Contains("..") || name.Contains('\\') || name.Contains(':') ||
                !names.Add(path) || names.Count > 30000 || file.Length is <= 0 or > 8 * MiB || (total += file.Length) > 128 * MiB)
                throw new InvalidDataException("客户端材质文件异常");
            using var source = file.Open();
            using var target = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
            if (path == "models/block/template_hanging_sign_rot_3.json")
            {
                WriteHangingSign(source, target);
                continue;
            }
            long remaining = file.Length;
            while (remaining > 0)
            {
                int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read == 0) throw new InvalidDataException("材质文件不完整");
                target.Write(buffer, 0, read);
                remaining -= read;
            }
            if (source.ReadByte() != -1) throw new InvalidDataException("材质文件长度异常");
        }
        // Do not replace a usable base with an empty pack after a format change.
        if (states < 1200 || models < 2500 || blocks < 1200 || !names.Contains("blockstates/stone.json") ||
            !names.Contains("models/block/stone.json") || !names.Contains("textures/block/stone.png"))
            throw new InvalidDataException("正式版材质不完整或格式已变化");
    }

    // 26.4 uses Euler rotations for two chain faces. The pinned mesher expects
    // axis/angle. Equal half-turns around X and Z reduce Y to 180 - Y (mod 360).
    private static void WriteHangingSign(Stream input, Stream output)
    {
        var model = JsonNode.Parse(input) ?? throw new InvalidDataException("悬挂式告示牌模型无效");
        if (model["elements"] is JsonArray elements)
            foreach (var part in elements)
            {
                if (part?["rotation"] is not JsonObject rotation || rotation.ContainsKey("axis") ||
                    rotation["x"]?.GetValue<double>() != 180 || rotation["z"]?.GetValue<double>() != -180 ||
                    rotation["y"]?.GetValue<double>() != -67.5) continue;
                rotation.Remove("x");
                rotation.Remove("y");
                rotation.Remove("z");
                rotation["axis"] = "y";
                rotation["angle"] = -112.5;
            }
        using var writer = new Utf8JsonWriter(output);
        model.WriteTo(writer);
    }
}
