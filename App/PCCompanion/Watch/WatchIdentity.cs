using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace PCCompanion.Watch;

internal sealed class WatchIdentity : IDisposable
{
    private static readonly string Store = Path.Combine(AppPaths.Config, "watch.dat");
    private sealed record Saved(byte[] PrivateKey, string[] Digests, Dictionary<string, Access>? Permissions = null);
    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }
    private readonly RSA _key = RSA.Create();
    public Pairings Clients { get; }

    public WatchIdentity()
    {
        string[] devices = [];
        Dictionary<string, Access>? permissions = null;
        if (File.Exists(Store))
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Store), null, DataProtectionScope.CurrentUser);
            var saved = JsonSerializer.Deserialize<Saved>(bytes) ?? throw new InvalidDataException();
            _key.ImportPkcs8PrivateKey(saved.PrivateKey, out _);
            devices = saved.Digests;
            permissions = saved.Permissions;
        }
        else
        {
            _key.KeySize = 3072;
            Save(devices, []);
        }
        Certificate = WatchServer.CreateCertificate(_key);
        Fingerprint = WatchServer.Fingerprint(_key);
        Clients = new Pairings(devices, Save, TimeProvider.System, permissions);
    }

    private void Save(string[] digests, Dictionary<string, Access> permissions)
    {
        var data = new Saved(_key.ExportPkcs8PrivateKey(), digests, permissions);
        byte[] bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(data), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(AppPaths.Config);
        var temp = Store + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, Store, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public void Dispose()
    {
        Certificate.Dispose();
        _key.Dispose();
    }
}
