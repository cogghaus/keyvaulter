namespace Keyvaulter;

/// <summary>A secret's identity. Never carries the value.</summary>
public sealed record SecretRef(string Name, string Folder);

/// <summary>What a write reports back. Never carries the value.</summary>
public sealed record WriteResult(string Name, string Folder, string Environment, int Length, string Fingerprint);

/// <summary>A backend failure (HTTP error, readback mismatch). The message never contains a secret value.</summary>
public sealed class SecretBackendException : Exception
{
    public SecretBackendException(string message) : base(message) { }
    public SecretBackendException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A place secrets can be stored: one implementation per kind of vault (docs/ADDING-A-VAULT.md).</summary>
/// <remarks>
/// kv has already checked the name, folder and environment against the config. Exception messages carry only
/// operation, name and HTTP status: never a value, a credential or a response body.
/// </remarks>
public interface ISecretTarget
{
    /// <summary>Names only, for the given folders of one environment. Absent folders are skipped.</summary>
    Task<IReadOnlyList<SecretRef>> ListAsync(string environment, IReadOnlyList<string> folders, CancellationToken ct = default);

    /// <summary>
    /// Names only, for the WHOLE environment in one call (recursive from the root path), whether or not
    /// the folder is configured. SecretRef.Folder is the path without a leading slash: "" for the root,
    /// "alpha" for /alpha, "alpha/sub" for a subfolder.
    /// </summary>
    Task<IReadOnlyList<SecretRef>> ListAllAsync(string environment, CancellationToken ct = default);

    /// <summary>Create, read back, verify. Throws SecretBackendException on any failure.</summary>
    Task<WriteResult> CreateAsync(string name, string folder, string environment, string value, CancellationToken ct = default);

    /// <summary>Update, read back, verify. Throws SecretBackendException on any failure.</summary>
    Task<WriteResult> UpdateAsync(string name, string folder, string environment, string value, CancellationToken ct = default);

    /// <summary>
    /// Read one secret's value. Throws SecretBackendException on any failure; the message carries
    /// operation, name and HTTP status only, never the value.
    /// </summary>
    Task<string> ReadAsync(string name, string folder, string environment, CancellationToken ct = default);

    Task DeleteAsync(string name, string folder, string environment, CancellationToken ct = default);
}
