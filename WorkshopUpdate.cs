// Copyright (C) 2026 xclqnsss
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Preloader.Core.Patching;

[PatcherPluginInfo("local.sultan.daily.workshop", "Daily Steward Workshop", "1.1.1")]
public sealed class WorkshopUpdate : BasePatcher
{
    public override void Initialize()
    {
        try { Log.LogInfo(Sync(Paths.GameRootPath)); }
        catch (Exception error) { Log.LogWarning("Workshop update skipped: " + error.Message); }
    }

    static readonly string[] Names = { "DailySteward.dll", "FateFilters.dll", "HandOrder.dll" };
    const string Manifest = "DailySteward.release";
    const string StateFile = "installed.txt";

    sealed class Release
    {
        internal readonly string Text;
        internal readonly int Number;
        internal readonly string[] Hashes;
        internal Release(string text)
        {
            string[] lines = text.Split('\n');
            if (lines.Length != 6 || lines[0] != "DailySteward.3117820.1" ||
                !int.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version < 1)
                throw new InvalidDataException("Invalid release format");
            using var key = ECDsa.Create();
            using var input = typeof(WorkshopUpdate).Assembly.GetManifestResourceStream("publisher.der");
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            key.ImportSubjectPublicKeyInfo(buffer.ToArray(), out _);
            if (!key.VerifyData(Encoding.ASCII.GetBytes(string.Join("\n", lines.Take(5))),
                                Convert.FromBase64String(lines[5]), HashAlgorithmName.SHA256))
                throw new InvalidDataException("Invalid publisher signature");
            Text = text;
            Number = version;
            Hashes = lines.Skip(2).Take(3).ToArray();
        }
    }

    static void NoLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked path: " + Path.GetFileName(path));
    }

    static string ReadSmall(string path)
    {
        NoLink(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > 4096) throw new IOException("Oversized receipt");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    static string Hash(string file)
    {
        NoLink(file);
        using var stream = File.OpenRead(file);
        if (stream.Length > 32 * 1024 * 1024) throw new IOException("Oversized plugin");
        using var digest = SHA256.Create();
        return Convert.ToHexString(digest.ComputeHash(stream));
    }

    static void CheckPlugin(string path, int i, Release expected)
    {
        if (Hash(path) != expected.Hashes[i] ||
            AssemblyName.GetAssemblyName(path).Name != Path.GetFileNameWithoutExtension(Names[i]))
            throw new InvalidDataException("Unexpected content: " + Names[i]);
    }

    // Inspect manifests only in this game's Steam library. Once bound, never follow a different item.
    static string WorkshopRoot(string root)
    {
        var common = Directory.GetParent(root);
        var apps = common?.Parent;
        if (apps == null || !apps.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) ||
            !common.Name.Equals("common", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(apps.FullName, "workshop", "content", "3117820");
    }

    static bool Candidate(string item, Release installed)
    {
        if (!Regex.IsMatch(Path.GetFileName(item), @"^[1-9][0-9]{0,19}$")) return false;
        try
        {
            string data = Path.Combine(item, "Package");
            string file = Path.Combine(data, Manifest);
            if (!File.Exists(file)) return false;
            NoLink(item); NoLink(data);
            var candidate = new Release(ReadSmall(file));
            if (candidate.Number < installed.Number ||
                (candidate.Number == installed.Number && !candidate.Hashes.SequenceEqual(installed.Hashes))) return false;
            for (int i = 0; i < Names.Length; i++)
                CheckPlugin(Path.Combine(data, Names[i]), i, candidate);
            return ReadSmall(file) == candidate.Text;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException ||
                                  e is CryptographicException || e is InvalidDataException || e is BadImageFormatException)
        {
            return false;
        }
    }

    static string Discover(string root, Release installed)
    {
        string content = WorkshopRoot(root);
        if (content == null || !Directory.Exists(content)) return null;
        NoLink(content);
        var matches = Directory.EnumerateDirectories(content).Where(d => Candidate(d, installed)).Take(2).ToArray();
        if (matches.Length > 1) throw new IOException("Multiple signed Workshop items; keeping local plugins");
        return matches.SingleOrDefault();
    }

    static string Source(string root, string bound)
    {
        Match match = Regex.Match(bound, @"^[A-Za-z]:\\(?:.+\\)?steamapps\\workshop\\content\\3117820\\([1-9][0-9]{0,19})$", RegexOptions.IgnoreCase);
        if (!match.Success || Path.GetFullPath(bound) != bound) throw new IOException("Invalid Workshop binding");
        string content = WorkshopRoot(root);
        if (content != null)
        {
            string moved = Path.Combine(content, match.Groups[1].Value);
            if (Directory.Exists(moved)) return moved;
        }
        return bound;
    }

    // The signed receipt is replaced last. An interrupted swap can be restored on the next launch.
    static void Recover(string state, string plugins, Release installed)
    {
        string marker = Path.Combine(state, "pending");
        if (!File.Exists(marker)) return;
        if (ReadSmall(marker) == installed.Number.ToString(CultureInfo.InvariantCulture))
        {
            for (int i = 0; i < Names.Length; i++)
                CheckPlugin(Path.Combine(state, Names[i] + ".old"), i, installed);
            for (int i = 0; i < Names.Length; i++)
            {
                string target = Path.Combine(plugins, Names[i]);
                if (Hash(target) == installed.Hashes[i]) continue;
                string tmp = Path.Combine(state, Names[i] + ".restore");
                File.Delete(tmp);
                File.Copy(Path.Combine(state, Names[i] + ".old"), tmp);
                CheckPlugin(tmp, i, installed);
                File.Replace(tmp, target, null);
            }
        }
        File.Delete(marker);
    }

    // Only staged files are disposable. Never remove rollback data or a pending marker.
    static void ClearStaging(string state)
    {
        if (File.Exists(Path.Combine(state, "pending"))) return;
        foreach (string name in Names.Append("receipt"))
        {
            string file = Path.Combine(state, name + ".new");
            try
            {
                if (!File.Exists(file)) continue;
                NoLink(file);
                File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string Sync(string root)
    {
        string bep = Path.Combine(root, "BepInEx");
        string plugins = Path.Combine(bep, "plugins");
        string state = Path.Combine(bep, "DailyStewardUpdate");
        string receipt = Path.Combine(state, StateFile);
        if (!File.Exists(receipt)) return "No installation receipt";
        NoLink(bep); NoLink(state); NoLink(plugins);
        string guard = Path.Combine(state, "sync.lock");
        if (File.Exists(guard)) NoLink(guard);
        using var gate = new FileStream(guard, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        string[] parts = ReadSmall(receipt).Split(new[] {'\n'}, 2);
        if (parts.Length != 2) throw new IOException("Invalid receipt");
        var installed = new Release(parts[1]);
        Recover(state, plugins, installed);
        try { return Apply(root, state, plugins, receipt, parts[0], installed); }
        finally { ClearStaging(state); }
    }

    static string Apply(string root, string state, string plugins, string receipt, string binding, Release installed)
    {
        if (binding == "-") return "Standalone installation";
        bool first = binding == "AUTO";
        string item = first ? Discover(root, installed) : Source(root, binding);
        if (item == null) return "Waiting for a complete signed Workshop item; using local plugins";
        string data = Path.Combine(item, "Package");
        string file = Path.Combine(data, Manifest);
        if (!File.Exists(file)) return "Workshop item unavailable; using installed version";
        NoLink(item); NoLink(data);
        var next = new Release(ReadSmall(file));
        string stagedReceipt = Path.Combine(state, "receipt.new");
        if (first && next.Number == installed.Number)
        {
            if (!next.Hashes.SequenceEqual(installed.Hashes)) throw new IOException("Conflicting release");
            for (int i = 0; i < Names.Length; i++) CheckPlugin(Path.Combine(plugins, Names[i]), i, installed);
            File.Delete(stagedReceipt);
            File.WriteAllText(stagedReceipt, item + "\n" + installed.Text);
            File.Replace(stagedReceipt, receipt, null);
            return "Bound Workshop item " + Path.GetFileName(item) + ", release " + installed.Number;
        }
        if (next.Number <= installed.Number) return "Current release " + installed.Number;
        for (int i = 0; i < Names.Length; i++)
        {
            CheckPlugin(Path.Combine(plugins, Names[i]), i, installed);
            string source = Path.Combine(data, Names[i]);
            CheckPlugin(source, i, next);
            if (installed.Hashes[i] == next.Hashes[i]) continue;
            string stage = Path.Combine(state, Names[i] + ".new");
            File.Delete(stage);
            File.Copy(source, stage);
            CheckPlugin(stage, i, next);
        }
        if (ReadSmall(file) != next.Text) throw new IOException("Steam is updating files");
        for (int i = 0; i < Names.Length; i++)
        {
            string backup = Path.Combine(state, Names[i] + ".old");
            File.Delete(backup);
            File.Copy(Path.Combine(plugins, Names[i]), backup);
            CheckPlugin(backup, i, installed);
        }
        File.Delete(stagedReceipt);
        File.WriteAllText(stagedReceipt, item + "\n" + next.Text);
        string pending = Path.Combine(state, "pending");
        File.WriteAllText(pending, installed.Number.ToString(CultureInfo.InvariantCulture));
        try
        {
            for (int i = 0; i < Names.Length; i++)
            {
                if (installed.Hashes[i] == next.Hashes[i]) continue;
                string target = Path.Combine(plugins, Names[i]);
                File.Replace(Path.Combine(state, Names[i] + ".new"), target, null);
                CheckPlugin(target, i, next);
            }
            File.Replace(stagedReceipt, receipt, null);
        }
        catch
        {
            Recover(state, plugins, installed);
            throw;
        }
        File.Delete(pending);
        return "Updated " + installed.Number + " -> " + next.Number;
    }
}
