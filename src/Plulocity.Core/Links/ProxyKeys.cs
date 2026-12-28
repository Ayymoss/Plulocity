using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Plulocity.Core.Links;

/// <summary>
/// What others know this proxy by. Everything comes from the private key, so that one small file is all there is to back
/// up: the certificate that shows who the proxy is, and the secrets of those it lets in.
/// </summary>
internal sealed class ProxyKey
{
    private readonly byte[] _private;

    private ProxyKey(string pem)
    {
        using var read = X509Certificate2.CreateFromPem(pem, pem);
        using var key = read.GetECDsaPrivateKey() ?? throw new CryptographicException("it holds no key");
        _private = key.ExportParameters(includePrivateParameters: true).D!;
        Fingerprint = Base64Url.EncodeToString(SHA256.HashData(read.RawData));
        // Windows cannot use one that was only ever in memory.
        Certificate = X509CertificateLoader.LoadPkcs12(read.Export(X509ContentType.Pfx), null);
    }

    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }

    /// <summary>What the game servers' agents say.</summary>
    public string AgentSecret => SecretFor("agents");

    /// <summary>The line for all game servers of this proxy.</summary>
    public string AgentLine => $"{Fingerprint}.{AgentSecret}";

    /// <summary>What a tool says that watches a network.</summary>
    public string ToolSecret(string network, string role) => SecretFor($"tool/{network}/{role}");

    private string SecretFor(string whom) => Base64Url.EncodeToString(HMACSHA256.HashData(_private, Encoding.UTF8.GetBytes("plulocity/" + whom)))[..32];

    /// <exception cref="InvalidDataException">The file is not what it should be.</exception>
    public static ProxyKey Load(string path)
    {
        try { return new(File.ReadAllText(path)); }
        catch (Exception e) when (e is CryptographicException or ArgumentException) { throw new InvalidDataException($"{path} is not a key of a proxy: {e.Message}", e); }
    }

    public static ProxyKey Create(string path)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=plulocity", key, HashAlgorithmName.SHA256);
        // Nobody looks at the dates. These are the widest that every reader takes.
        using var certificate = request.CreateSelfSigned(new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), new(2049, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var pem = certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem() + "\n";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new StreamWriter(path, options)) file.Write(pem);
        return new(pem);
    }
}

/// <summary>
/// The proxy's key and, while it is being changed, the next one. Both have to be in the servers' settings before the
/// proxy goes over to the new one, so that nobody is without a proxy in between.
/// </summary>
internal sealed class ProxyKeys
{
    private readonly string _current, _next;

    public ProxyKeys(string directory)
    {
        (_current, _next) = (Path.Combine(directory, "proxy.pem"), Path.Combine(directory, "proxy-next.pem"));
        IsNew = !File.Exists(_current);
        Current = IsNew ? ProxyKey.Create(_current) : ProxyKey.Load(_current);
        if (File.Exists(_next)) Next = ProxyKey.Load(_next);
    }

    /// <summary>True if there was none, as on the first start, or after the folder with it was lost.</summary>
    public bool IsNew { get; }
    public ProxyKey Current { get; private set; }
    public ProxyKey? Next { get; private set; }

    /// <summary>What to put into the servers' settings.</summary>
    public string AgentLine => Next is null ? Current.AgentLine : $"{Current.AgentLine},{Next.AgentLine}";

    /// <summary>Makes the next key, if there is none yet.</summary>
    public void Prepare() => Next ??= ProxyKey.Create(_next);

    /// <summary>Called when the next key has become the current one.</summary>
    public event Action? Changed;

    /// <summary>Goes over to the next key. New connections use it at once. Those with servers stay, and tools have to come back.</summary>
    /// <exception cref="InvalidOperationException">There is none.</exception>
    public void Change()
    {
        if (Next is null) throw new InvalidOperationException("there is no new key yet");
        File.Move(_next, _current, overwrite: true);
        (Current, Next) = (Next, null);
        Changed?.Invoke();
    }
}
