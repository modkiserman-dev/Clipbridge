using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipBridge;

/// <param name="Away">The device said goodbye when it closed; cleared by its next message.</param>
public sealed record Member(string Name, string Platform, string? Pub, long LastSeen, bool Away = false);

/// <param name="Token">Access token for a relay server that requires one (sent as "Authorization: Bearer"), or null.</param>
public sealed record StateData(int Version, string DeviceId, string? Name, string Key, Group Group, Dictionary<string, Member> Members, string? Cursor, string? Token = null);

/// <summary>This device's identity, its group secret and the known members. Stored with DPAPI for the current Windows user.</summary>
public sealed class DeviceState : IDisposable
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClipBridge state v1");
    readonly object sync = new();
    readonly string path;
    StateData data;
    readonly ECDiffieHellman key;
    public event Action? Changed;

    public DeviceState(string path)
    {
        this.path = path;
        if (File.Exists(path))
        {
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            try { data = JsonSerializer.Deserialize<StateData>(plain, Protocol.Json) ?? throw new InvalidDataException(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            if (data.Version != 1 || Crypto.FromB64(data.DeviceId).Length != 16) throw new InvalidDataException("저장된 기기 정보가 손상되었습니다.");
            data.Group.Validate();
            data = data with { Members = data.Members ?? new() };
            key = ECDiffieHellman.Create();
            key.ImportPkcs8PrivateKey(Crypto.FromB64(data.Key), out _);
        }
        else
        {
            key = Crypto.NewKey();
            data = new StateData(1, Crypto.B64(Crypto.Random(16)), null, Crypto.B64(key.ExportPkcs8PrivateKey()), Group.Create(), new(), null);
            Save();
        }
    }

    public string DeviceId => data.DeviceId;
    public string Name { get { lock (sync) return data.Name ?? Crypto.CleanName(Environment.MachineName, "Windows PC"); } }
    public string Public => Crypto.Public(key);
    public Group Group { get { lock (sync) return data.Group; } }
    public string? Cursor { get { lock (sync) return data.Cursor; } }
    /// <summary>Access token for the relay server, kept encrypted with the rest of this state.</summary>
    public string? Token { get { lock (sync) return data.Token; } }
    public ECDiffieHellman Key => key;

    public IReadOnlyList<KeyValuePair<string, Member>> Members
    {
        get { lock (sync) return data.Members.Where(m => m.Key != data.DeviceId).OrderByDescending(m => m.Value.LastSeen).ToList(); }
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(data, Protocol.Json);
        try
        {
            byte[] sealedData = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, sealedData);
            File.Move(temp, path, true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    void Update(Func<StateData, StateData> change, bool notify = true)
    {
        lock (sync) { data = change(data); Save(); }
        if (notify) Changed?.Invoke();
    }

    public void SetName(string name) => Update(d => d with { Name = Crypto.CleanName(name, Crypto.CleanName(Environment.MachineName, "Windows PC")) });
    public void SetCursor(string? cursor) => Update(d => d with { Cursor = cursor }, notify: false);
    public void SetToken(string? token) => Update(d => d with { Token = string.IsNullOrWhiteSpace(token) ? null : token.Trim() });

    /// <summary>Switches to another group (after pairing or rotation) and forgets members of the old one unless kept.</summary>
    public void SetGroup(Group group, bool keepMembers)
    {
        group.Validate();
        Update(d => d with { Group = group, Cursor = null, Members = keepMembers ? d.Members : new() });
    }

    /// <summary>Records a message from a device, sent at <paramref name="at"/> (its own clock, capped at now).</summary>
    public void SeeMember(string id, string name, string? platform, string? pub, long at)
    {
        if (id == DeviceId) return;
        at = Math.Min(at, Crypto.Now);
        Update(d =>
        {
            var members = new Dictionary<string, Member>(d.Members);
            members.TryGetValue(id, out var old);
            bool newer = old == null || at > old.LastSeen;
            members[id] = new Member(Crypto.CleanName(name, "기기"), platform ?? old?.Platform ?? "", pub ?? old?.Pub,
                newer ? at : old!.LastSeen, newer ? false : old!.Away);
            return d with { Members = members };
        });
    }

    /// <summary>Marks a device as closed (it said goodbye at <paramref name="at"/>), so it shows as offline at once.</summary>
    public void MarkAway(string id, long at)
    {
        at = Math.Min(at, Crypto.Now);
        Update(d =>
        {
            if (!d.Members.TryGetValue(id, out var old) || at < old.LastSeen) return d;
            var members = new Dictionary<string, Member>(d.Members) { [id] = old with { Away = true, LastSeen = at } };
            return d with { Members = members };
        });
    }

    /// <summary>Marks the devices that sent nothing since <paramref name="since"/> as offline.</summary>
    public void MarkSilentAway(long since) => Update(d =>
    {
        var silent = d.Members.Where(m => m.Key != d.DeviceId && !m.Value.Away && m.Value.LastSeen < since).Select(m => m.Key).ToList();
        if (silent.Count == 0) return d;
        var members = new Dictionary<string, Member>(d.Members);
        foreach (string id in silent) members[id] = members[id] with { Away = true };
        return d with { Members = members };
    });

    public void RemoveMember(string id) => Update(d =>
    {
        var members = new Dictionary<string, Member>(d.Members);
        members.Remove(id);
        return d with { Members = members };
    });

    public void Dispose() => key.Dispose();
}
